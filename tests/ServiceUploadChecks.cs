using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ChapGiti.Domain.Printing;

namespace ChapGiti.Acceptance;

internal static class ServiceUploadChecks
{
    private static byte[] Zip(params (string Name,string Body)[] parts)
    {
        using var bytes=new MemoryStream();
        using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
            foreach(var part in parts){using var writer=new StreamWriter(zip.CreateEntry(part.Name).Open(),new UTF8Encoding(false));writer.Write(part.Body);}
        return bytes.ToArray();
    }
    internal static byte[] SourceArchive() => Zip(("brief.txt","sample"),("content.txt","sample"));
    internal static byte[] WordXml()=>Zip(
        ("[Content_Types].xml","<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>"),
        ("_rels/.rels","<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument' Target='word/document.xml'/></Relationships>"),
        ("word/document.xml","<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>جزوه آزمایشی</w:t></w:r></w:p></w:body></w:document>"));
    private static byte[] LegacyWord()
    {
        var data=new byte[512*12];
        void U16(int p,int v)=>BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(p),(ushort)v);
        void I32(int p,int v)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(p),v);
        new byte[]{0xd0,0xcf,0x11,0xe0,0xa1,0xb1,0x1a,0xe1}.CopyTo(data,0);
        U16(24,0x3e);U16(26,3);U16(28,0xfffe);U16(30,9);U16(32,6);I32(44,1);I32(48,1);I32(56,4096);I32(60,-2);I32(68,-2);
        for(int i=0;i<109;i++)I32(76+i*4,i==0?0:-1);
        for(int i=0;i<128;i++)I32(512+4*i,i==0?-3:i is 1 or 9 or 10?-2:i is >=2 and <=8?i+1:-1);
        void Dir(int offset,string name,byte kind,int sector,int length)
        {
            Encoding.Unicode.GetBytes(name).CopyTo(data,offset);U16(offset+64,2*(name.Length+1));data[offset+66]=kind;data[offset+67]=1;
            I32(offset+68,-1);I32(offset+72,-1);I32(offset+76,-1);I32(offset+116,sector);I32(offset+120,length);
        }
        Dir(1024,"Root Entry",5,-2,0);I32(1024+76,1);
        Dir(1152,"WordDocument",2,2,4096);I32(1152+68,2);Dir(1280,"0Table",2,10,0);U16(1536,0xa5ec);U16(1538,0xc1);
        return data;
    }
    private static byte[] Psd()
    {
        var bytes=new byte[43];"8BPS"u8.CopyTo(bytes);bytes[5]=1;bytes[13]=3;bytes[17]=1;bytes[21]=1;bytes[23]=8;bytes[25]=3;
        return bytes;
    }
    private static async Task<(int Status,JsonObject Body)> Submit(Action<bool,string> check, HttpClient owner, string service,int expected,params (string Name,byte[] Data)[] files)
    {
        using var form=new MultipartFormDataContent();
        form.Add(JsonContent.Create(new{idempotencyKey=Guid.NewGuid(),service,title="جزوهٔ واحد آزمون",deliveryAddress="نشانی مصنوعی آزمون",deliveryMethod="shipping",termsAccepted=true,
            spec=new{pages=120,quantity=1,size="raghi",paper="white",color="bw",binding="soft"}}),"payload");
        foreach(var file in files){
            var bytes=new ByteArrayContent(file.Data);
            // Some clients identify valid OOXML attachments as a generic Office document.
            bytes.Headers.ContentType=new(Path.GetExtension(file.Name)==".docx" ? "application/x-office-document" : PrivateDocumentFormat.Types[Path.GetExtension(file.Name)]);
            form.Add(bytes,"file",file.Name);
        }
        using var response=await owner.PostAsync("/api/orders",form);
        var body=await response.Content.ReadFromJsonAsync<JsonObject>();
        check((int)response.StatusCode==expected,$"{service} intake with {files.Length} files -> {expected} (actual {(int)response.StatusCode}, {body?["code"]})");
        return ((int)response.StatusCode,body!);
    }
    public static async Task VerifySingleFilePolicies(Action<bool,string> check, HttpClient client, byte[] pdf)
    {
        foreach (var service in new[] {"book-printing","booklet-printing"})
            await Submit(check,client,service,400,("one.pdf",pdf),("two.pdf",pdf));
        await Submit(check,client,"page-layout",201,("layout.zip",Zip(("brief.txt","sample"),("content.txt","sample"))));
    }

    public static async Task Run(Action<bool,string> check,HttpClient owner,HttpClient admin,HttpClient other,HttpClient guest,byte[] pdf,bool allServices=true)
    {
        var docx=WordXml();var doc=LegacyWord();var psd=Psd();var zip=Zip(("brief.txt","نمونه"));
        foreach(var file in new[]{(".doc",doc),(".docx",docx),(".psd",psd),(".zip",zip)})
            check(PrivateDocumentFormat.IsValid(file.Item2,file.Item1),"valid structure for "+file.Item1);
        check(!PrivateDocumentFormat.IsValid(zip,".docx"),"a general archive is not a Word package");
        check(!PrivateDocumentFormat.IsValid(doc[..600],".doc"),"truncated Word container rejected");
        check(!PrivateDocumentFormat.IsValid(Zip(("folder/../unwanted.txt","sample")),".zip"),"invalid archive member rejected without extraction");
        check(!PrivateDocumentFormat.IsValid(Zip(("oversized.txt",new string('x',2*1024*1024))),".zip"),"archive expansion limit enforced");
        check(PrivateDocumentFormat.MatchesDeclaration(".docx","application/zip") && PrivateDocumentFormat.IsValid(docx,".docx"),
            "Word packages identified as ZIP by a browser retain their verified DOCX type");
        using var anonymousPolicies = await guest.GetAsync("/api/orders/file-policies");
        check((int)anonymousPolicies.StatusCode == 401, "anonymous intake policy request requires a customer session");
        var policies=await owner.GetFromJsonAsync<JsonObject>("/api/orders/file-policies");
        check(policies?["booklet-printing"]?["minimumFiles"]?.GetValue<int>()==1 && policies["page-layout"]?["minimumFiles"]?.GetValue<int>()==2,"public intake contract reflects distinct service requirements");
        foreach (var (service, value) in policies!)
        {
            var single = service is "book-printing" or "booklet-printing";
            check(value!["maximumFiles"]!.GetValue<int>() == (single ? 1 : 3) &&
                value["maximumTotalBytes"]!.GetValue<long>() == (single ? 1L : 3L) * value["maxFileSize"]!.GetValue<int>() &&
                value["maximumFileBytes"]!.GetValue<int>() == 104857600 &&
                value["finalProductionRequirements"]!.AsArray().Single()!.ToString() == ".pdf" &&
                value["preferredExtension"]!.ToString() == ".pdf" && value["serviceCode"]!.ToString() == service,
                "catalog policy exposes authoritative count, total and preferred format for " + service);
        }
        Task<(int Status,JsonObject Body)> Send(string service,int expected,params (string Name,byte[] Data)[] files) =>
            Submit(check,owner,service,expected,files);
        var created=await Send("booklet-printing",201,("جزوه.docx",docx));var id=created.Body["id"]!.ToString();
        var detail=(await owner.GetFromJsonAsync<JsonObject>("/api/customer/orders/"+id))!;
        check(detail["specification"]?["deliveryAddress"]?.ToString()=="نشانی مصنوعی آزمون" && detail["specification"]?["deliveryMethod"]?.ToString()=="shipping" && detail["approvedFileId"]==null,"order retains its own address and Word is not approved for production");
        var fileId=detail["files"]![0]!["id"]!.ToString();
        foreach(var (client,url,status) in new[]{(owner,"customer",200),(admin,"admin",200),(other,"customer",404),(guest,"admin",401)}){
            using var response=await client.GetAsync("/api/"+url+"/files/"+fileId+"?preview=true");
            check((int)response.StatusCode==status,"private Word recipient boundary "+status);
            if(status==200){var downloaded=await response.Content.ReadAsByteArrayAsync();check(response.Content.Headers.ContentDisposition?.DispositionType=="attachment" &&
                response.Content.Headers.ContentType?.MediaType==PrivateDocumentFormat.Types[".docx"] && docx.SequenceEqual(downloaded),"DOCX downloads with its verified MIME and exact bytes");}
        }
        (await admin.PostAsJsonAsync("/api/admin/orders/"+id+"/open",new{})).EnsureSuccessStatusCode();
        var opened=await owner.GetFromJsonAsync<JsonObject>("/api/customer/orders/"+id);
        var version=opened!["order"]!["version"]!.GetValue<long>();
        using(var invalid=await admin.PostAsJsonAsync("/api/admin/orders/"+id+"/files/approve",new{idempotencyKey=Guid.NewGuid(),expectedVersion=version,fileId})){
            var result=await invalid.Content.ReadFromJsonAsync<JsonObject>();
            check((int)invalid.StatusCode==409 && result?["code"]?.ToString()=="ORDER_APPROVED_FILE_INVALID","Word cannot be approved for production (actual "+(int)invalid.StatusCode+" "+result?["code"]+")");
        }
        var patch=new{title="جزوهٔ ویرایش شده",deliveryAddress="نشانی جدید آزمون",notes="توضیح خصوصی",version};
        async Task Patch(HttpClient client,int expected){
            using var r=await client.PatchAsJsonAsync("/api/customer/orders/"+id+"/request",patch);
            check((int)r.StatusCode==expected,"request edit result "+expected);
        }
        await Patch(other,404);await Patch(owner,200);await Patch(owner,409);
        var edited=await admin.GetFromJsonAsync<JsonObject>("/api/admin/orders/"+id);
        check(edited?["order"]?["spec"]?["requestEdits"]?[0]?["before"]?["deliveryAddress"]?.ToString()=="نشانی مصنوعی آزمون","edit history persists the previous value and revision");
        if(allServices){
        await Send("book-printing",201,("one.doc",doc));await Send("book-printing",201,("one.docx",docx));
        var printingCopy=await Send("booklet-printing",201,("one.pdf",pdf));
        var editable=printingCopy.Body["id"]!.ToString();
        var adminPath="/api/admin/orders/"+editable;
        async Task<long> CurrentVersion()=>(await admin.GetFromJsonAsync<JsonObject>(adminPath))!["order"]!["version"]!.GetValue<long>();
        async Task SendOffer(){
            using var result=await admin.PostAsJsonAsync(adminPath+"/quotes",new {idempotencyKey=Guid.NewGuid(),expectedVersion=await CurrentVersion(),amountToman=123400,scopeText="چاپ جزوهٔ آزمایشی"});
            check(result.IsSuccessStatusCode,"administrator sends a priced offer for the reviewed booklet PDF");
        }
        (await admin.PostAsJsonAsync(adminPath+"/open",new{})).EnsureSuccessStatusCode();
        await SendOffer();
        async Task<JsonNode> Offer()=>(await admin.GetFromJsonAsync<JsonObject>(adminPath))!["quotes"]!.AsArray().Last()!;
        var previous=await Offer();var previousVersion=await CurrentVersion();
        var edit=new{title="عنوان تازهٔ جزوه",notes="ویرایش آزمایشی",deliveryAddress="نشانی نمونه",version=previousVersion};
        (await admin.PatchAsJsonAsync(adminPath+"/request",edit)).EnsureSuccessStatusCode();
        var revised=(await admin.GetFromJsonAsync<JsonObject>(adminPath))!;
        check(revised["order"]!["status"]!.ToString()=="review" && revised["quotes"]![0]!["state"]!.ToString()=="superseded","editing a sent quote returns the request to review and retires the former offer");
        async Task<int> Decide(JsonNode q,long version){
            using var r=await owner.PostAsJsonAsync("/api/customer/orders/"+editable+"/quote/accept",new {idempotencyKey=Guid.NewGuid(),expectedVersion=version,quoteId=q["id"]!.ToString(),quoteVersion=q["version"]!.GetValue<long>()});
            return (int)r.StatusCode;
        }
        check(await Decide(previous,previousVersion)==409,"customer cannot accept stale terms after the administrator edits the request");
        await SendOffer();check(await Decide(await Offer(),await CurrentVersion())==200,"customer can accept the renewed offer");
        using(var closed=await owner.PatchAsJsonAsync("/api/customer/orders/"+editable+"/request",new{title="پس از پذیرش",notes="",deliveryAddress="",version=await CurrentVersion()}))
            check((int)closed.StatusCode==409,"direct request editing closes after customer approval");
        await Send("publishing",201,("one.pdf",pdf),("two.doc",doc),("three.docx",docx));
        await Send("page-layout",400,("text.docx",docx));
        await Send("page-layout",201,("text.docx",docx),("cover.psd",psd));
        await Send("page-layout",201,("text.docx",docx),("cover.psd",psd),("materials.zip",zip));
        await Send("book-printing",201,("cover.psd",psd));
        await Send("book-printing",201,("materials.zip",zip));
        check(policies!["booklet-printing"]!["allowedExtensions"]!.AsArray().Any(ext=>ext!.ToString()==".zip") && !PrivateDocumentFormat.IsValid(pdf,".zip"),"booklet accepts a verified ZIP and rejects mislabeled PDF bytes");
        await Send("book-printing",400,("1.pdf",pdf),("2.pdf",pdf),("3.pdf",pdf),("4.pdf",pdf));
        }
        var tid=Guid.NewGuid().ToString();
        async Task Ticket(int expected){
            using var form=new MultipartFormDataContent();
            foreach(var (key,val) in new[]{("idempotencyKey",tid),("subject","فایل‌های آموزشی"),("message","فایل‌های ساختگی آزمون پشتیبانی"),("orderId",id)})form.Add(new StringContent(val),key);
            foreach(var (name,b) in new[]{("document.docx",docx),("cover.psd",psd),("materials.zip",zip)})form.Add(new ByteArrayContent(b),"files",name);
            using var res=await owner.PostAsync("/api/tickets/attachments",form);
            check((int)res.StatusCode==expected,"order-linked initial three-format message -> "+expected);
        }
        await Ticket(201);await Ticket(200);
        var thread=await admin.GetFromJsonAsync<JsonObject>("/api/admin/tickets/"+tid);
        var attachments=thread!["messages"]!.AsArray().Single()!["attachments"]!.AsArray();
        check(attachments.Count==3 && attachments[0]!["mime"]!.ToString()==PrivateDocumentFormat.Types[".docx"],"first message persists full Word MIME once alongside PSD and ZIP");
    }
}
