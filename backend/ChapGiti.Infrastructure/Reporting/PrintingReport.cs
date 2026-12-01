using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ChapGiti.Domain.Printing;

namespace ChapGiti.Infrastructure.Reporting;

internal sealed class PrintingReport(IConfiguration config, IContentDefaults defaults) : IPrintingReport
{
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly string[] Headings = ["ردیف","کد پیگیری","نام مشتری","عنوان کتاب، جزوه یا پروژه","نوع خدمت","قطع","صفحات","تیراژ","کاغذ","نوع چاپ","صحافی","تاریخ ثبت"];
    private static readonly Lazy<string> Font = new(() =>
    {
        using var resource=typeof(PrintingReport).Assembly.GetManifestResourceStream("ChapGiti.ReportFont")!;
        using var buffer=new MemoryStream();
        resource.CopyTo(buffer);
        return Convert.ToBase64String(buffer.ToArray());
    });
    private static string Fa(object? value) => string.Concat((Convert.ToString(value,CultureInfo.InvariantCulture) ?? "")
        .Select(c=>c is >= '0' and <= '9' ? (char)('۰'+c-'0') : c is >= '٠' and <= '٩' ? (char)('۰'+c-'٠') : c));
    private static string Date(DateTimeOffset value, bool time=false)
    {
        var tehran=TimeZoneInfo.ConvertTime(value,TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).DateTime;
        var cal=new PersianCalendar();
        return Fa($"{cal.GetYear(tehran)}/{cal.GetMonth(tehran):00}/{cal.GetDayOfMonth(tehran):00}"+(time?$"  {tehran:HH:mm}":""));
    }
    private string Option(JsonObject spec,string kind,string? code)
    {
        if(string.IsNullOrEmpty(code))return "—";
        var saved=(spec["catalogSnapshot"]?["options"] as JsonArray)?.FirstOrDefault(x=>
            x?["kind"]?.ToString()==kind && x["code"]?.ToString()==code)?["label"]?.ToString();
        var legacy=defaults.Root["options"]?[kind]?[code];
        return saved ?? (legacy as JsonObject)?["label"]?.ToString() ?? (legacy as JsonValue)?.ToString() ?? "—";
    }
    private string Html(IReadOnlyList<Dictionary<string,object?>> orders,DateTimeOffset generated)
    {
        var body=new StringBuilder(); long quantity=0; int row=0;
        foreach(var order in orders)
        {
            var spec=JsonNode.Parse(order.Str("spec"))?.AsObject()??new();
            var details=spec["details"] as JsonObject;
            string? Field(string key)=>details?[key]?.ToString();
            var copies=spec["quantity"]?.ToString();
            if(int.TryParse(copies,out var n))quantity+=n;
            string? Legacy(string key, params (string Code,string Label)[] options) =>
                options.FirstOrDefault(item=>item.Code==spec[key]?.ToString()).Label;
            var paper=details==null? Legacy("paper",("white","تحریر سفید"),("cream","بالکی کرم"),("coated","گلاسه")) :
                string.Join(" / ",new[]{Field("bwPages")!="0"?Field("bwPaper"):null,Field("colorPages")!="0"?Field("colorPaper"):null}
                    .Where(x=>!string.IsNullOrEmpty(x)).Distinct().Select(x=>Option(spec,"bookPapers",x)));
            string?[] cells=[(++row).ToString(),order.Str("code"),order.Str("customer"),order.Str("title"),
                PrintServiceRequirements.Services.GetValueOrDefault(order.Str("service")),Option(spec,"bookSizes",spec["size"]?.ToString()),
                spec["pages"]?.ToString(),copies,paper,details==null?Legacy("color",("color","تمام‌رنگی"),("bw","سیاه و سفید")):Option(spec,"textPrints",Field("printType")),
                details==null?Legacy("binding",("soft","شومیز"),("hard","جلد سخت"),("spiral","فنری")):bool.TryParse(Field("printOnly"),out var unbound) && unbound?"بدون صحافی":Option(spec,"bookBindings",Field("bindingStyle")),
                DateTimeOffset.TryParse(order.Str("created_at"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var created)?Date(created):null];
            body.Append("<tr>");
            foreach(var cell in cells) body.Append("<td>").Append(WebUtility.HtmlEncode(Fa(string.IsNullOrWhiteSpace(cell)?"—":cell))).Append("</td>");
            body.Append("</tr>");
        }
        return $$"""
        <!doctype html><html dir="rtl" lang="fa"><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; font-src data:">
        <title>لیست سفارش‌های در حال چاپ — چاپ گیتی</title><style>
        @font-face{font-family:Giti;src:url(data:font/woff2;base64,{{Font.Value}}) format('woff2');font-weight:100 900}
        @page{size:A4 landscape;margin:10mm 9mm 14mm;@bottom-center{content:"صفحه " counter(page,persian) " از " counter(pages,persian);font:9pt Giti} }
        *{box-sizing:border-box}body{font:10pt Giti,sans-serif;margin:0;color:#171717}h1{font-size:17pt;margin:0 0 2mm}p{margin:0 0 4mm}
        table{width:100%;border-collapse:collapse;table-layout:fixed;text-align:right}th,td{border:0.25mm solid #777;padding:1.4mm;vertical-align:top;overflow-wrap:anywhere}
        th{background:#eee;font-size:9pt}th:nth-child(1){width:4%}th:nth-child(4){width:15%}th:nth-child(7),th:nth-child(8){width:5%}thead{display:table-header-group}tr{break-inside:avoid}
        </style></head><body><h1>لیست سفارش‌های در حال چاپ — چاپ گیتی</h1>
        <p>زمان تهیه {{Date(generated,true)}}　 ·　 تعداد سفارش‌ها {{Fa(orders.Count)}}　 ·　 مجموع تیراژ مشخص {{Fa(quantity)}}</p>
        <table><thead><tr>{{string.Concat(Headings.Select(h=>"<th>"+h+"</th>"))}}</tr></thead><tbody>
        {{(row==0?"<tr><td colspan=\"12\">سفارشی در حال چاپ نیست.</td></tr>":body.ToString())}}</tbody></table></body></html>
        """;
    }
    private string Browser()
    {
        var configured=config["Reports:ChromiumPath"];
        var folders=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86};
        var candidates=folders.SelectMany(f=>new[]{"Google/Chrome/Application/chrome.exe","Microsoft/Edge/Application/msedge.exe"}.Select(p=>Path.Combine(Environment.GetFolderPath(f),p)));
        string? binary=string.IsNullOrWhiteSpace(configured)?candidates.FirstOrDefault(File.Exists):configured;
        if(binary==null || !Path.IsPathFullyQualified(binary) || !File.Exists(binary))throw Unavailable();
        return binary;
    }
    private static UseCaseException Unavailable()=>new(ErrorKind.Unavailable,"تولید PDF در دسترس نیست. مسیر مرورگر گزارش را بررسی کنید.",code:"PRINT_REPORT_UNAVAILABLE");
    public async Task<byte[]> Render(IReadOnlyList<Dictionary<string,object?>> orders,DateTimeOffset generatedAt,CancellationToken cancellation)
    {
        var browser=Browser();
        if(!await Slots.WaitAsync(TimeSpan.FromSeconds(5),cancellation))throw Unavailable();
        DirectoryInfo? directory=null;
        try
        {
            directory=Directory.CreateTempSubdirectory("chap-print-report-");
            var html=Path.Combine(directory.FullName,"orders.html");
            var pdf=Path.Combine(directory.FullName,"orders.pdf");
            await File.WriteAllTextAsync(html,Html(orders,generatedAt),Encoding.UTF8,cancellation);
            var start=new ProcessStartInfo(browser){CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=directory.FullName,RedirectStandardError=true,RedirectStandardOutput=true};
            foreach(var arg in new[]{"--headless","--disable-gpu","--disable-background-networking","--disable-sync","--disable-extensions","--no-first-run","--no-pdf-header-footer","--disable-component-update","--user-data-dir="+Path.Combine(directory.FullName,"profile"),"--print-to-pdf="+pdf,new Uri(html).AbsoluteUri}) start.ArgumentList.Add(arg);
            using var process=Process.Start(start)??throw Unavailable();
            process.BeginErrorReadLine();process.BeginOutputReadLine();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch(OperationCanceledException)
            {
                if(!process.HasExited)process.Kill(entireProcessTree:true);
                await process.WaitForExitAsync(CancellationToken.None);
                cancellation.ThrowIfCancellationRequested();
                throw Unavailable();
            }
            if(process.ExitCode!=0 || !File.Exists(pdf))throw Unavailable();
            var bytes=await File.ReadAllBytesAsync(pdf,cancellation);
            if(!bytes.AsSpan().StartsWith("%PDF-"u8))throw Unavailable();
            return bytes;
        }
        finally
        {
            try { if(directory!=null)directory.Delete(recursive:true); }
            finally {Slots.Release();}
        }
    }
}
