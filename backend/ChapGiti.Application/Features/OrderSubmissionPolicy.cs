using ChapGiti.Domain.Printing;

namespace ChapGiti.Application.Features;

public sealed record ServiceUploadPolicy(string ServiceCode, string Label, string[] AllowedExtensions, int MinimumFiles, int MaximumFiles, int MaxFileSize)
{
    public string PreferredExtension => ".pdf";
    public int MaximumFileBytes => MaxFileSize;
    public long MaximumTotalBytes => (long)MaximumFiles * MaxFileSize;
    public bool SingleArchiveAllowed => ServiceCode == "page-layout";
    public string[] RequiredDocumentRoles => ServiceCode switch
    {
        "page-layout" => ["متن اصلی", "مدارک صفحه‌آرایی"],
        "cover-design" => ["اطلاعات و طرح جلد"],
        "publishing" => ["اثر و مدارک نشر"],
        "catalog-printing" => ["محتوای کاتالوگ یا نشریه"],
        _ => ["فایل اصلی چاپ"]
    };
    public bool RequiresFiles => MinimumFiles > 0;
    public bool RequiresMultipleFiles => MinimumFiles > 1;
    public string[] FinalProductionRequirements => [".pdf"];
    public string[] FinalProductionFileRequirements => FinalProductionRequirements;
}

public sealed class OrderSubmissionPolicy(TicketAttachmentPolicy limits, IContentRepository settings)
{
    private ServiceUploadPolicy For(string service, JsonObject minimums)
    {
        if (!PrintServiceRequirements.Services.TryGetValue(service, out var label))
            throw new UseCaseException(ErrorKind.Invalid, "خدمت چاپ انتخاب‌شده معتبر نیست.", code:"ORDER_SERVICE_INVALID");
        return new(service, label, PrivateDocumentFormat.Types.Keys.ToArray(),
            minimums[service]?.GetValue<int>() ?? (service == "page-layout" ? 2 : 1), service is "book-printing" or "booklet-printing" ? 1 : limits.MaxFiles, limits.MaxBytes);
    }
    public int MaxFileSize => limits.MaxBytes;
    public async Task<Dictionary<string,ServiceUploadPolicy>> All()
    {
        var row=await settings.ReadSetting("orderFileMinimums");
        var minimums=row==null ? new JsonObject() : ValidateMinimums(JsonNode.Parse(row.Str("value")));
        return PrintServiceRequirements.Services.Keys.ToDictionary(key=>key,key=>For(key,minimums));
    }

    public static JsonObject ValidateMinimums(JsonNode? node)
    {
        var data = Input.Object(node);
        foreach(var entry in data)
        {
            if(!PrintServiceRequirements.Services.ContainsKey(entry.Key) || entry.Value is not JsonValue value ||
                !value.TryGetValue<int>(out var count) || count is <1 or >2 ||
                (entry.Key is "book-printing" or "booklet-printing") && count!=1)
                throw new UseCaseException(ErrorKind.Invalid,"حداقل فایل این خدمت معتبر نیست.",code:"ORDER_REQUIREMENTS_INVALID");
        }
        return data;
    }

    internal async Task<List<TicketUpload>> Prepare(string service, IReadOnlyList<IUploadContent> uploads)
    {
        if(!(await All()).TryGetValue(service,out var policy)) throw new UseCaseException(ErrorKind.Invalid,"خدمت چاپ انتخاب‌شده معتبر نیست.",code:"ORDER_SERVICE_INVALID");
        if(uploads.Count < 1 || uploads.Count > limits.MaxFiles)
            throw new UseCaseException(ErrorKind.Invalid, policy.MaximumFiles == 1
                ? "برای ثبت این درخواست یک فایل انتخاب کنید." : "تعداد فایل‌های انتخاب‌شده برای این خدمت معتبر نیست.", code:"ORDER_FILE_COUNT");
        foreach(var upload in uploads)
            if(!policy.AllowedExtensions.Contains(Path.GetExtension(Uri.UnescapeDataString(upload.EncodedFileName ?? "")).ToLowerInvariant()))
                throw new UseCaseException(ErrorKind.Invalid, "این فرمت برای خدمت انتخاب‌شده مجاز نیست.", code:"ORDER_FILE_TYPE");
        try {return await limits.Prepare(uploads);}
        catch(UseCaseException e) when(e.Code=="TICKET_ATTACHMENT_INVALID_TYPE") {throw new UseCaseException(ErrorKind.Invalid,e.Message,code:"ORDER_FILE_TYPE_INVALID");}
    }
    internal async Task ValidateNewIntake(string service, IReadOnlyList<TicketUpload> files)
    {
        var policy = (await All())[service];
        if (files.Count > policy.MaximumFiles)
            throw new UseCaseException(ErrorKind.Invalid, "برای این خدمت یک فایل انتخاب کنید. چند مدرک را می‌توانید در یک ZIP بفرستید.", code: "ORDER_FILE_COUNT");
        if (files.Count < policy.MinimumFiles &&
            !(policy.SingleArchiveAllowed && files.Count == 1 && files[0].Mime == PrivateDocumentFormat.Types[".zip"]))
            throw new UseCaseException(ErrorKind.Invalid, "تعداد مدارک انتخاب‌شده برای این خدمت کافی نیست.", code: "ORDER_FILE_COUNT");
        if (files.Sum(file => (long)file.Size) > policy.MaximumTotalBytes)
            throw new UseCaseException(ErrorKind.TooLarge, "حجم مجموع فایل‌ها بیش از سقف این خدمت است.", code: "UPLOAD_TOTAL_TOO_LARGE");
    }

    public static JsonObject Validate(JsonNode? node)
    {
        var values = Input.Object(node);
        if (values.Any(pair => !PrintServiceRequirements.Services.ContainsKey(pair.Key)))
            throw new UseCaseException(ErrorKind.Invalid, "خدمت ناشناخته در تنظیمات مدارک چاپ وجود دارد.", code: "ORDER_REQUIREMENTS_INVALID");
        var result = new JsonObject();
        foreach (var service in PrintServiceRequirements.Services.Keys)
        {
            if (service == "booklet-printing" && !values.ContainsKey(service)) { result[service] = false; continue; }
            if (values[service] is not JsonValue value || !value.TryGetValue<bool>(out var required))
                throw new UseCaseException(ErrorKind.Invalid, "الزام فایل هر خدمت باید مشخص باشد.", code: "ORDER_REQUIREMENTS_INVALID");
            result[service] = required;
        }
        return result;
    }
}
