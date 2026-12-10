[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$bin=Join-Path $env:ProgramFiles 'IIS Express'
$exe=Join-Path $bin 'iisexpress.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'IIS Express is required for the isolated request filtering test.' }
[xml]$template=Get-Content (Join-Path $root 'deploy/iis/web.config') -Raw
$limit=[long]$template.configuration.'system.webServer'.security.requestFiltering.requestLimits.maxAllowedContentLength
$httpTemplate=Get-Content (Join-Path $root 'deploy/iis/switch-http.ps1') -Raw
if($limit -ne 315621376 -or $httpTemplate -notmatch ('maxAllowedContentLength="'+$limit+'"')) { throw 'HTTP/HTTPS site limits differ from the approved multipart envelope.' }
$dir=Join-Path $root ('.qa/iis-filter-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -Path $dir -ItemType Directory
$site=New-Item -Path (Join-Path $dir 'site') -ItemType Directory
$probe=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$probe.Start()
$port=([Net.IPEndPoint]$probe.LocalEndpoint).Port
$probe.Stop()
[xml]$config=Get-Content (Join-Path $bin 'config/templates/PersonalWebServer/applicationhost.config') -Raw
$local=$config.configuration.'system.applicationHost'.sites.site
$local.name='ChapGitiReadiness'
$local.application.virtualDirectory.physicalPath=$site.FullName
$local.bindings.binding.bindingInformation=":${port}:localhost"
$configPath=Join-Path $dir 'applicationhost.config'
$config.Save($configPath)
$udp8=[Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText((Join-Path $site.FullName 'web.config'),@"
<configuration><system.web><compilation targetFramework="4.0" /><httpRuntime maxRequestLength="204800" executionTimeout="300" /></system.web><system.webServer><httpErrors errorMode="Detailed"/><security><requestFiltering><requestLimits maxAllowedContentLength="$limit"/></requestFiltering></security></system.webServer></configuration>
"@,$udp8)
# A private echo handler distinguishes a filter pass from merely reaching IIS.
[IO.File]::WriteAllText((Join-Path $site.FullName 'echo.ashx'),@'
<%@ WebHandler Language="C#" Class="CountBody" %>
using System.Web;
public class CountBody : IHttpHandler {
    public bool IsReusable { get { return false; } }
    public void ProcessRequest(HttpContext context) {
        if (!context.Request.IsLocal) { context.Response.StatusCode=403; return; }
        long size=0;
        byte[] buffer=new byte[65536];
        using(var body=context.Request.GetBufferlessInputStream(true)) {
            int n;
            while((n=body.Read(buffer,0,buffer.Length))>0) size+=n;
        }
        context.Response.ContentType="text/plain";
        context.Response.Write(size.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
'@,$udp8)
Add-Type -AssemblyName System.Net.Http
Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @'
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
public class SyntheticBody : HttpContent {
    private readonly long size;
    public SyntheticBody(long size) { this.size=size; Headers.ContentLength=size; }
    protected override bool TryComputeLength(out long length) { length=size; return true; }
    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context) {
        byte[] buffer = new byte[65536];
        for(long left=size;left>0;) {
            int n=(int)System.Math.Min(left,buffer.Length);
            await stream.WriteAsync(buffer,0,n).ConfigureAwait(false);
            left-=n;
        }
    }
}
'@
$server=Start-Process -FilePath $exe -ArgumentList @("/config:`"$configPath`"","/site:ChapGitiReadiness",'/systray:false') -WorkingDirectory $dir -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $dir 'iis.out') -RedirectStandardError (Join-Path $dir 'iis.err')
$handler=[Net.Http.HttpClientHandler]::new()
$handler.UseProxy=$false
$client=[Net.Http.HttpClient]::new($handler)
$client.Timeout=[TimeSpan]::FromMinutes(3)
$client.DefaultRequestHeaders.ExpectContinue=$true
$url="http://localhost:$port/echo.ashx"
try {
    $ready=$false
    for ($i=0;$i -lt 60 -and !$ready;$i++) {
        if($server.HasExited){throw ('Isolated IIS Express failed. Evidence '+$dir)}
        try {$ready=($client.GetStringAsync($url).GetAwaiter().GetResult().Trim() -eq '0')} catch {Start-Sleep -Milliseconds 400}
    }
    if(!$ready){throw ('IIS Express handler did not become ready. Evidence '+$dir)}
    Write-Output 'PASS isolated IIS Express loopback echo'
    function Confirm-Body([Net.Http.HttpContent]$content,[long]$bytes) {
        try {
            $response=$client.PostAsync($url,$content).GetAwaiter().GetResult()
            try {
                $actual=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult().Trim()
                if([int]$response.StatusCode -ne 200 -or $actual -cne $bytes.ToString()){throw ('Handler byte count differs at '+$bytes+' HTTP '+[int]$response.StatusCode)}
                Write-Output ("PASS IIS Request Filtering forwarded $bytes body bytes to the handler")
            } finally {$response.Dispose()}
        } finally {$content.Dispose()}
    }
    $form=[Net.Http.MultipartFormDataContent]::new()
    foreach($number in 1..3){$form.Add([SyntheticBody]::new(104857600),'files',("test-$number.pdf"))}
    $multipartLength=$form.Headers.ContentLength
    if($multipartLength -le (3*104857600) -or $multipartLength -gt $limit){throw 'Unexpected multipart length.'}
    Confirm-Body $form $multipartLength
    Confirm-Body ([SyntheticBody]::new($limit)) $limit
    # A real request declares limit+1 with Expect: 100-continue. IIS can reject it before receiving its body.
    $oversize=[SyntheticBody]::new($limit+1)
    try {
        $response=$client.PostAsync($url,$oversize).GetAwaiter().GetResult()
        try {
            $body=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            [IO.File]::WriteAllText((Join-Path $dir 'filter-rejection.html'),$body,$udp8)
            $signature=if([int]$response.StatusCode -eq 413){'413\.1\b'}else{'404\.13\b'}
            if([int]$response.StatusCode -notin @(404,413) -or $body -notmatch $signature -or $body -notmatch 'RequestFilteringModule'){throw ('Unable to attribute rejection to IIS Request Filtering. HTTP '+[int]$response.StatusCode+' evidence '+$dir)}
            Write-Output ('PASS RequestFilteringModule rejects limit+1 at HTTP '+[int]$response.StatusCode+' (substatus in '+$dir+')')
        } finally {$response.Dispose()}
    } finally {$oversize.Dispose()}
} finally {
    $client.Dispose()
    if(!$server.HasExited){$server.Kill(); $server.WaitForExit()}
    $server.Dispose()
}
