using System.Security.Cryptography;
using ChapGiti.Application.Notifications;
using ChapGiti.Domain.Orders;

namespace ChapGiti.Application.Features;

public sealed class OrderService(
    IOrderRepository repository,
    ITicketRepository tickets,
    IUnitOfWork unitOfWork,
    SessionService sessions,
    PrintCatalogService catalog,
    CutTariffService tariffs,
    IPrivateFileStore files,
    OrderQuoteService proposals,
    NotificationPublisher notifications,
    OrderSubmissionPolicy submission,
    OrderPdfFiles pdfs,
    OrderCorrectionService corrections,
    IOrderCorrectionRepository correctionRepository,
    IAdminOrderRepository adminOrders,
    OrderViewService views,
    ChapGiti.Application.Orders.IOrderInboxRepository inbox)
{
    public async Task AuthorizeIntake() => await sessions.Customer();

    public async Task<UseCaseResult> Quote(JsonObject body)
    {
        await sessions.Customer();
        await sessions.Limit("quote", 120);
        var pricing = await catalog.Pricing();
        await catalog.ValidateSelections(body);
        return UseCaseResult.Json(await tariffs.Estimate(pricing, pricing.Validate(body)));
    }

    public async Task<UseCaseResult> Create(JsonObject body, IReadOnlyList<IUploadContent>? initialFiles = null)
    {
        await sessions.Limit("orders", 12);
        var customer = (await sessions.Customer())!;
        await proposals.RequireAvailable();
        var title = Input.Text(body, "title", 2, 160);
        var service = Input.Text(body, "service", 0, 60, "book-printing");
        var notes = Input.Text(body, "notes", 0, 3000);
        var address = Input.Text(body, "deliveryAddress", 0, 1000);
        var deliveryMethod = Input.Text(body, "deliveryMethod", 0, 16);
        if (deliveryMethod is not ("" or "pickup" or "shipping") || (deliveryMethod == "pickup" && address.Length > 0))
            throw new UseCaseException(ErrorKind.Invalid, "روش تحویل با نشانی درخواست مطابقت ندارد.", code: "ORDER_DELIVERY_METHOD_INVALID");
        var email = Input.Text(body, "email", 0, 254);
        if (email != "" && !Regex.IsMatch(email, @"^[^\s@]+@[^\s@]+\.[^\s@]+$"))
            throw new UseCaseException(ErrorKind.Invalid, "ایمیل معتبر نیست.");
        if (body["phone"] != null && Input.Phone(body) != customer.Str("phone"))
            throw new UseCaseException(ErrorKind.Invalid, "شماره سفارش باید با شماره واردشده یکسان باشد.");
        var pricing = await catalog.Pricing();
        await catalog.ValidateSelections(Input.Object(body["spec"]));
        var spec = pricing.Validate(body["spec"]);
        spec.Remove("catalogSnapshot");
        spec.Remove("deliveryConditions");
        spec.Remove("quoteSpecifications");
        spec.Remove("primaryFileId");
        if (body["termsAccepted"] is not JsonValue consent || !consent.TryGetValue<bool>(out var accepted) || !accepted)
            throw new UseCaseException(ErrorKind.Invalid, "پذیرش شرایط ثبت سفارش و حریم خصوصی الزامی است.", code: "ORDER_TERMS_REQUIRED");
        var prepared = await submission.Prepare(service, initialFiles ?? []);
        var fingerprintData = new JsonObject
        {
            ["title"] = title, ["service"] = service, ["notes"] = notes, ["email"] = email,
            ["spec"] = spec.DeepClone(), ["initialFileHash"] = prepared[0].Digest, ["initialFileName"] = prepared[0].Name
        };
        if (prepared.Count > 1)
            fingerprintData["moreFiles"] = System.Text.Json.JsonSerializer.SerializeToNode(prepared.Skip(1).Select(f=>new { f.Name, f.Digest }));
        if (deliveryMethod.Length > 0) fingerprintData["deliveryMethod"] = deliveryMethod;
        if (address.Length > 0) fingerprintData["deliveryAddress"] = address;
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintData.ToJsonString())));
        var id = Input.Id(body);
        string code = "";
        var eventId = Input.NewId();
        var created = Input.Now();
        long total = 0;
        bool manualEstimate = false;
        var written = new List<string>();
        Dictionary<string, object?>? old;
        try
        {
            old = await unitOfWork.Transaction(async () =>
        {
            var existing = await repository.LockExistingOrder(id);
            if (existing != null)
            {
                var oldSpec = JsonNode.Parse(existing.Str("spec")) as JsonObject;
                if (existing.Str("customer_id") != customer.Str("id") || existing.Str("phone") != customer.Str("phone") ||
                    oldSpec?["submissionFingerprint"]?.GetValue<string>() != fingerprint)
                    throw new UseCaseException(ErrorKind.Conflict, "شناسه درخواست قبلاً استفاده شده است.");
                return existing;
            }
            await submission.ValidateNewIntake(service, prepared);
            await catalog.LockForSubmission();
            await catalog.ValidateSelections(spec);
            var currentPricing = await catalog.Pricing();
            spec = currentPricing.Validate(spec);
            JsonObject? quote;
            try { quote = await tariffs.Estimate(currentPricing, spec, includeSnapshot: true); }
            catch (UseCaseException error) when (service=="booklet-printing" &&
                error.Code is "CUT_TARIFF_NOT_CONFIGURED" or "CUT_TARIFF_APPROVAL_REQUIRED" or "FINISHING_TARIFF_NOT_CONFIGURED")
            { quote = null; }
            total = quote?["total"]?.GetValue<long>() ?? 0;
            var saved = (JsonObject)spec.DeepClone();
            saved["catalogSnapshot"] = await catalog.Snapshot(spec);
            saved["customerNotes"] = notes;
            if (quote != null) saved["priceBreakdown"] = quote.DeepClone();
            else
            {
                saved.Remove("priceBreakdown");
                saved["manualEstimate"] = true;
                manualEstimate = true;
            }
            if (deliveryMethod.Length > 0) saved["deliveryMethod"] = deliveryMethod;
            saved["deliveryAddress"] = address;
            saved["requestRevision"] = 1;
            saved["requiresPdf"] = true; // Final production still requires a reviewed PDF.
            saved["termsAcceptedAt"] = created;
            saved["submissionFingerprint"] = fingerprint;
            for (var attempt=0; attempt<5; attempt++)
            {
                code=TrackingCode.Generate();
                if (!await repository.TrackingCodeInUse(code)) break;
                if (attempt==4) throw new UseCaseException(ErrorKind.Unavailable,"ساخت کد پیگیری انجام نشد. دوباره تلاش کنید.");
            }
            await repository.InsertOrder(id, code, customer.Str("first_name") + " " + customer.Str("last_name"), customer.Str("phone"), email, title, service, saved.ToJsonString(), total, created, customer.Str("id"));
            foreach (var input in prepared)
            {
                var file = await pdfs.SaveInput(id, input, written);
                if (input.Mime == "application/pdf" && saved["primaryFileId"] == null) saved["primaryFileId"] = file.Id;
            }
            await correctionRepository.SaveSpecification(id, saved.ToJsonString());
            await repository.InsertInitialEvent(eventId, id, created);
            await notifications.Publish(new(ChapGiti.Domain.Notifications.NotificationEvent.RequestCreated, eventId, id, customer.Str("id"), ToAdministrators: true));
            await notifications.Publish(new(ChapGiti.Domain.Notifications.NotificationEvent.RequestReceived, eventId, id, customer.Str("id")));
            return null;
        });
        }
        catch { await pdfs.Cleanup(written); throw; }
        if (old != null)
            return UseCaseResult.Json(new
            {
                id = old["id"],
                code = old["code"],
                estimate = JsonNode.Parse(old.Str("spec"))?["manualEstimate"]?.GetValue<bool>() == true ? null : old["estimate"]
            });
        return UseCaseResult.Json(new
        {
            id,
            code,
            estimate = (long?)(manualEstimate ? null : total)
        }, created: true);
    }

    public async Task<UseCaseResult> EditRequest(string id, JsonObject body, bool administrator)
    {
        var actor = administrator ? (await sessions.Admin())! : (await sessions.Customer())!;
        if(body.Any(field=>field.Key is not ("title" or "deliveryAddress" or "notes" or "version")))
            throw new UseCaseException(ErrorKind.Invalid, "فقط مشخصات درخواست قابل ویرایش است.");
        var title=Input.Text(body,"title",2,160);
        var address=Input.Text(body,"deliveryAddress",0,1000);
        var notes=Input.Text(body,"notes",0,3000);
        var version=Input.Number(body,"version",1,int.MaxValue);
        await unitOfWork.Transaction(async () =>
        {
            var order=await adminOrders.LockOrder(id);
            if(order==null || !administrator && order.Str("customer_id")!=actor.Str("id"))
                throw new UseCaseException(ErrorKind.NotFound,"سفارش پیدا نشد.");
            if(order.Num("version")!=version)
                throw new UseCaseException(ErrorKind.Conflict,"سفارش تغییر کرده است. نسخهٔ جدید را دریافت کنید.",code:"ORDER_VERSION_CONFLICT");
            var status=order.Str("status");
            if(status is not ("new" or "review" or "awaiting_customer_approval") ||
                (await proposals.History(id)).Any(q=>q.Str("state")=="accepted"))
                throw new UseCaseException(ErrorKind.Conflict,"ویرایش مستقیم پس از تأیید یا بسته‌شدن درخواست مجاز نیست.",code:"ORDER_EDIT_CLOSED");
            var spec=JsonNode.Parse(order.Str("spec"))!.AsObject();
            var old=new JsonObject {["title"]=order.Str("title"),["deliveryAddress"]=spec["deliveryAddress"]?.ToString()??"",["notes"]=spec["customerNotes"]?.ToString()??""};
            var updated=new JsonObject {["title"]=title,["deliveryAddress"]=address,["notes"]=notes};
            if(JsonNode.DeepEquals(old,updated)) return false;
            var revision=(spec["requestRevision"]?.GetValue<int>()??1)+1;
            var now=Input.Now();
            var role=administrator?"admin":"customer";
            var history=spec["requestEdits"] as JsonArray;
            if(history==null) spec["requestEdits"]=history=new JsonArray();
            history.Add(new JsonObject {["revision"]=revision,["at"]=now,["actor"]=role+":"+actor.Str("id"),["before"]=old,["after"]=updated});
            if (address.Length > 0 && spec.ContainsKey("deliveryMethod")) spec["deliveryMethod"]="shipping";
            spec["deliveryAddress"]=address; spec["customerNotes"]=notes; spec["requestRevision"]=revision;
            var requiresNewQuote = status == "awaiting_customer_approval";
            if(requiresNewQuote)
            {
                await proposals.SupersedeSentQuotes(id);
                status="review";
            }
            if(await repository.UpdateRequest(id,version,title,spec.ToJsonString(),status,now)!=1)
                throw new UseCaseException(ErrorKind.Conflict,"سفارش هم‌زمان تغییر کرده است.",code:"ORDER_VERSION_CONFLICT");
            var eventId = Input.NewId();
            await adminOrders.InsertEvent(eventId,id,status,"مشخصات درخواست ویرایش شد.",role,now);
            await notifications.Publish(new(ChapGiti.Domain.Notifications.NotificationEvent.RequestEdited, eventId, id,
                order.Str("customer_id"), ToAdministrators: !administrator, RequiresNewQuote: !administrator && requiresNewQuote));
            return true;
        });
        return UseCaseResult.Json(new { ok=true });
    }

    public async Task<UseCaseResult> Track(JsonObject body)
    {
        await sessions.Limit("track", 25);
        var customer = (await sessions.Customer())!;
        var code = Input.NormalizeDigits(Input.Text(body, "code", 8, 30)).ToUpperInvariant();
        var phone = customer.Str("phone");
        if (body["phone"] != null && Input.Phone(body) != phone) throw new UseCaseException(ErrorKind.NotFound,"سفارش پیدا نشد.");
        var order = await repository.TrackOrder(code, phone, customer.Str("id")) ?? throw new UseCaseException(ErrorKind.NotFound, "سفارشی با این مشخصات پیدا نشد.");
        await AddCustomerAttention(order, customer.Str("id"));
        return await TrackingResult(order);
    }

    public async Task<UseCaseResult> CustomerOrders(int page, int pageSize, string group = "", string attention = "", string service = "")
    {
        var customer = (await sessions.Customer())!;
        if (page is < 1 or > 100000 || pageSize is < 1 or > 50)
            throw new UseCaseException(ErrorKind.Invalid, "شماره صفحه یا تعداد سفارش‌ها معتبر نیست.");
        var statuses = OrderGroups.StatusFilter(group);
        var result = await inbox.Page(new(new("customer",customer.Str("id")),statuses,"",attention,(page-1)*pageSize,pageSize,Service:service));
        return UseCaseResult.Json(new
        {
            items = result.Items,
            total = result.Total,
            page,
            pageSize
        });
    }

    public async Task<UseCaseResult> CustomerOrder(string id)
    {
        var customer = (await sessions.Customer())!;
        return await unitOfWork.ReadOnly(() => ReadCustomerOrder(id, customer.Str("id")));
    }

    private async Task<UseCaseResult> ReadCustomerOrder(string id, string customerId)
    {
        // Capture before loading the snapshot: a later concurrent event must not
        // be acknowledged merely because it arrived while details were loading.
        var observedSequence = await views.Latest(id, new NotificationRecipient("customer", customerId));
        var order = await repository.CustomerOrder(id, customerId)
            ?? throw new UseCaseException(ErrorKind.NotFound, "سفارش مورد نظر پیدا نشد.");
        // Only the owner's saved production specification is public to this account.
        // Historical pricing breakdown and internal/admin fields remain private.
        var saved = JsonNode.Parse(order.Str("spec")) as JsonObject;
        var specification = new JsonObject();
        foreach (var key in new[] { "pages", "quantity", "size", "paper", "color", "binding", "details", "customerNotes", "requiresPdf", "catalogSnapshot", "deliveryAddress", "deliveryMethod", "requestRevision", "manualEstimate" })
            if (saved?[key] != null)
                specification[key] = saved[key]!.DeepClone();
        var finalConditions = OrderProductionReadiness.CurrentConditions(order, (await correctionRepository.Corrections(id)).LastOrDefault());
        if (finalConditions != null)
        {
            finalConditions = (JsonObject)finalConditions.DeepClone();
            foreach (var key in new[]{"issuedBy","acceptedBy","acceptanceId","specificationVersion"})
                finalConditions.Remove(key);
        }
        if(saved?["manualEstimate"]?.GetValue<bool>()==true) order["estimate"]=null;
        order.Remove("spec");
        await AddCustomerAttention(order, customerId);
        return UseCaseResult.Json(new
        {
            order, finalConditions,
            openTicketId = await tickets.SupportsOrderLinks() ? await tickets.ActiveOrderTicket(customerId, id, false) : null,
            events = await repository.TrackingEvents(id),
            specification,
            requiresBinding = OrderWorkflow.RequiresBinding(saved ?? new JsonObject()),
            maxFileSize = submission.MaxFileSize,
            files = (await correctionRepository.Files(id)).Select(file => new { file.Id, file.Name, file.Size, created_at = file.CreatedAt, file.RevisionId, file.FileVersion }),
            quotesAvailable = await proposals.Available(),
            quotes = await proposals.History(id),
            correctionsAvailable = await corrections.Available(),
            corrections = await corrections.History(id),
            approvedFileId = order.GetValueOrDefault("approved_file_id"),
            orderViewsAvailable = await views.Available(),
            viewSequence = observedSequence
        });
    }

    public async Task<UseCaseResult> Download(string id)
    {
        var customer = (await sessions.Customer())!;
        var file = await repository.FindOwnedFile(id, customer.Str("id"))
            ?? throw new UseCaseException(ErrorKind.NotFound, "فایل پیدا نشد.");
        return UseCaseResult.File(await files.OpenOrderFile(file.Str("object_key")), ChapGiti.Domain.Printing.PrivateDocumentFormat.Types.GetValueOrDefault(Path.GetExtension(file.Str("name")).ToLowerInvariant(), "application/octet-stream"), file.Str("name"), sandbox: true);
    }

    private async Task AddCustomerAttention(Dictionary<string,object?> order,string customerId)
    {
        var card=await inbox.Page(new(new("customer",customerId),"","","",0,1,Id:order.Str("id")));
        order["attention"]=card.Items.FirstOrDefault()?.GetValueOrDefault("attention");
    }

    private async Task<UseCaseResult> TrackingResult(Dictionary<string, object?> order)
    {
        var spec = JsonNode.Parse(order.Str("spec")) as JsonObject ?? new JsonObject();
        if(spec["manualEstimate"]?.GetValue<bool>()==true) order["estimate"]=null;
        order.Remove("spec");
        return UseCaseResult.Json(new
        {
            order,
            requiresBinding = OrderWorkflow.RequiresBinding(spec),
            events = await repository.TrackingEvents(order.Str("id"))
        });
    }

    public async Task<UseCaseResult> Upload(string orderId, IUploadContent upload, string? revisionId = null, Guid? requestId = null)
    {
        var customer = await sessions.Customer();
        await sessions.Limit("upload", 20);
        if (await repository.FindOwnedOrder(orderId, upload.OrderCode, customer!.Str("id")) == null)
            throw new UseCaseException(ErrorKind.NotFound, "سفارش معتبر نیست.");
        var prepared = await pdfs.Prepare(upload);
        var written = new List<string>();
        bool replay = false;
        ChapGiti.Application.Orders.OrderFileRecord saved;
        try
        {
            saved = await unitOfWork.Transaction(async () =>
            {
                var order = await repository.LockOwnedOrder(orderId, upload.OrderCode, customer!.Str("id")) ?? throw new UseCaseException(ErrorKind.NotFound, "سفارش معتبر نیست.");
                if (requestId is { } key)
                {
                    var duplicate = (await correctionRepository.Files(orderId)).FirstOrDefault(f => f.Id == key.ToString("D"));
                    if (duplicate != null)
                    {
                        if (duplicate.Name != prepared.Name || duplicate.Size != prepared.Bytes.Length || revisionId != null && duplicate.RevisionId != revisionId)
                            throw new UseCaseException(ErrorKind.Conflict,"مشخصات فایل با ارسال قبلی تفاوت دارد.",code:"ORDER_UPLOAD_CONFLICT");
                        await using var old = await files.OpenOrderFile(duplicate.ObjectKey);
                        var existingDigest = await SHA256.HashDataAsync(old);
                        if (!SHA256.HashData(prepared.Bytes).SequenceEqual(existingDigest))
                            throw new UseCaseException(ErrorKind.Conflict,"محتوای فایل با ارسال قبلی تفاوت دارد.",code:"ORDER_UPLOAD_CONFLICT");
                        replay = true;
                        return duplicate;
                    }
                }
                if (!new[] { "new", "review" }.Contains(order.Str("status")))
                    throw new UseCaseException(ErrorKind.Conflict, "ارسال فایل در این مرحله مجاز نیست.");
                var latest = (await correctionRepository.Corrections(orderId)).LastOrDefault();
                if (latest != null && latest.State != "requested")
                    throw new UseCaseException(ErrorKind.Conflict,
                    "فایل جدید فقط برای درخواست اصلاح باز قابل ارسال است؛ نتیجهٔ بازبینی را منتظر بمانید.", code: "CORRECTION_UPLOAD_CLOSED");
                if (revisionId != null && (latest == null || latest.Id != revisionId))
                    throw new UseCaseException(ErrorKind.Conflict,
                    "نسخهٔ اصلاحیه تغییر کرده است؛ اطلاعات سفارش را دوباره دریافت کنید.", code: "CORRECTION_VERSION_CONFLICT");
                if (latest == null && order.Str("information_request") != "")
                    await corrections.RequireAvailable();
                var file = await pdfs.Save(order.Str("id"), prepared, latest?.Id, written, requestId);
                await correctionRepository.SetApprovedFile(orderId, null);
                if (await adminOrders.UpdateOrder(order.Str("status"), order.GetValueOrDefault("final_price") == null ? null : order.Num("final_price"),
                    order.Str("admin_notes"), Input.Now(), orderId, order.Num("version")) != 1)
                    throw new UseCaseException(ErrorKind.Conflict, "سفارش هم‌زمان تغییر کرده است.", code: "ORDER_VERSION_CONFLICT");
                return file;
            });
        }
        catch
        {
            await pdfs.Cleanup(written);
            throw;
        }
        return UseCaseResult.Json(new
        {
            saved.Id,
            saved.Name,
            saved.Size,
            saved.RevisionId,
            saved.FileVersion
        }, created: !replay);
    }
}
