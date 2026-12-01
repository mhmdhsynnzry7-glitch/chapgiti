using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ChapGiti.AuthenticationTests;

internal static class PrintingReportScenarios
{
    internal static async Task Run(Action<bool,string> check, MemoryApiData data, HttpClient admin, HttpClient customer)
    {
        const string route="/api/admin/orders/printing-report.pdf";
        using(var denied=await customer.GetAsync(route))
            check((int)denied.StatusCode==401,"customer session cannot download the production report");
        async Task<byte[]> Report(string name)
        {
            using var response=await admin.GetAsync(route);
            var pdf=await response.Content.ReadAsByteArrayAsync();
            check(response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType=="application/pdf" &&
                response.Content.Headers.ContentDisposition?.DispositionType=="attachment" && pdf.AsSpan().StartsWith("%PDF-"u8),
                "authorized administrator receives downloadable "+name+" PDF");
            var evidence=Environment.GetEnvironmentVariable("CHAP_ORDER_EVIDENCE");
            if(!string.IsNullOrEmpty(evidence))await File.WriteAllBytesAsync(Path.Combine(evidence,name+".pdf"),pdf);
            return pdf;
        }
        var empty=await Report("printing-empty");
        int Pages(byte[] pdf)=>Regex.Matches(Encoding.Latin1.GetString(pdf),@"/Type\s*/Page\b").Count;
        check(Pages(empty)==1,"empty printing report is one readable page");
        for(int i=0;i<75;i++)
        {
            var id=Guid.NewGuid().ToString();
            data.Orders[id]=new(){["id"]=id,["status"]=i<72?"printing":"ready",["code"]="GITI-"+(21000+i),["service"]=i%3==0?"booklet-printing":"book-printing",
                ["title"]=i==0?"جزوهٔ آموزش چاپ":i<72?"نمونهٔ آزمایشی شماره "+(i+1):"نباید در گزارش باشد",["customer"]="مشتری آزمایشی",
                ["created_at"]="2026-11-26T09:05:00Z",["spec"]=new JsonObject{["pages"]=48,["quantity"]=25,["size"]="raghi",["paper"]="white",["color"]="bw",["binding"]="soft"}.ToJsonString()};
        }
        var multi=await Report("printing-orders-sample");
        check(Pages(multi)>=2 && Encoding.Latin1.GetString(multi).Contains("/FontFile"),"multi-page printing report embeds its typeface");
        using var former=await admin.GetAsync("/api/admin/export");
        check((int)former.StatusCode==404,"former CSV export is retired");
    }
}
