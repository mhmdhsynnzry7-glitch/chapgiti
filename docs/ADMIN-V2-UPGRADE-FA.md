# ارتقای دستی چاپ گیتی به رابط مدیریت نسخهٔ ۲

این دستورالعمل برای مسئول استقرار در پنجرهٔ نگهداری مورد تأیید مالک است. برای بازبینی نسخهٔ محلی از `npm.cmd run dev` استفاده کنید. نتایج اجرای محلی و محدودیت‌های پذیرش روی SQL Server 2025 Express در [گزارش آمادگی انتشار](ADMIN-V2-RELEASE-READINESS-FA.md) آمده است.

## ۱. تطبیق مقصد و تمرین در staging

1. شناسهٔ commit، manifest و SHA-256 بستهٔ تأییدشده را ثبت کنید. در یک مسیر staging تازه و خارج از web root، ZIP را استخراج و `node.exe .\scripts\verify-release.mjs` را پیش از افزودن تنظیمات خصوصی اجرا کنید. بسته و فایل‌های نسخهٔ قبلی و تنظیمات ویژهٔ همان نصب را نگه دارید.
2. مشخصات ثبت‌شده برای مقصد عبارت‌اند از میزبان `srv3231192225`، دیتابیس `ChapGiti` روی SQL Server 2025 Express، سایت و pool با نام `Giti` و سرویس `GitiNode`. مسیر برنامه `C:\Giti\app`، دادهٔ خصوصی `C:\Giti\data` و پراکسی `C:\inetpub\giti-proxy\web.config` است. این مقادیر را با نصب واقعی و مجوز همان محیط تطبیق دهید. روی ماشین توسعه instance پیش‌فرض محلی استفاده می‌شود.
3. در staging جداگانه، از دیتابیس و مسیر خصوصی مختص staging استفاده کنید. ارسال واقعی SMS و Push را خاموش نگه دارید. نسخهٔ Node سازگار با manifest، امکان اجرای مرورگر محلی برای PDF و دسترسی حساب سرویس را آزمایش کنید. ورود مشتری و مدیر، تیکت با سه فایل، تشخیص replay، PDF چندصفحه‌ای، ارتباط SignalR، دانلود مجاز و رد دانلود توسط کاربر دیگر را از مسیر HTTPS پراکسی امتحان کنید.
4. قبل از پنجرهٔ ارتقا، فهرست دقیق EF و تاریخچهٔ قدیمی را با نسخهٔ برنامه تطبیق دهید. برای اختلاف با تاریخچهٔ شناخته‌شده، نام مقصد، checksum یا شناسهٔ migration، کار را پیش از نوشتن متوقف کنید. پروفایل قدیمی تست ۰۰۵ و وضعیت پذیرش SQL 2025 در گزارش محلی درج شده‌اند.

```sql
SELECT SERVERPROPERTY('MachineName') AS machine_name,
       SERVERPROPERTY('InstanceName') AS instance_name,
       SERVERPROPERTY('ProductVersion') AS product_version,
       DB_NAME() AS database_name;
SELECT * FROM dbo.Schema_Migrations;
SELECT MigrationId, ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;
```

## ۲. نسخهٔ بازگشت و بکاپ

- ورودی نوشتنی مربوط به سایت را در پنجرهٔ نگهداری ببندید، انتقال‌های در جریان را تمام کنید و فقط `GitiNode` همان نصب را متوقف کنید. وضعیت listenerهای ۳۰۰۰ و ۵۱۰۰ و writerهای SQL برنامه را بررسی کنید.
- قبل از تغییر، snapshot خواندنی از شمارش و مقادیر کلیدی سفارش‌ها، فایل‌ها و نسخه‌ها، تیکت‌ها، مشتریان، مدیران، تعرفه‌ها، تنظیمات و slugهای مقاله و خدمت بگیرید. در محل خصوصی inventory فایل‌ها، اندازه و SHA-256 را نگه دارید. اطلاعات شخصی یا رشتهٔ اتصال را وارد گزارش عمومی نکنید.
- یک مسیر **تازه و یکتا** خارج از Git و فضای وب برای بکاپ انتخاب کنید که هویت سرویس SQL به آن دسترسی داشته باشد. مثال زیر روی اتصال تأییدشده به همان دیتابیس اجرا می‌شود. مسیر فیزیکی مقصد را مسئول SQL در SSMS یا متغیر sqlcmd مقداردهی می‌کند.

```sql
IF DB_NAME() <> N'ChapGiti' THROW 50000, 'Unexpected database', 1;
BACKUP DATABASE [ChapGiti] TO DISK = N'$(ApprovedNewBackupPath)'
  WITH COPY_ONLY, CHECKSUM, STATS = 10;
RESTORE VERIFYONLY FROM DISK = N'$(ApprovedNewBackupPath)' WITH CHECKSUM;
```

- نتیجهٔ هر دو دستور، زمان، مسیر و SHA-256 فایل را در دفتر استقرار ثبت کنید. برای آمادگی بازیابی، در staging مجزا نیز restore آزمایشی انجام دهید. شکست backup/verification مانع تعویض نسخه است.
- با حفظ ACL از پوشهٔ داده، محتویات `uploads`، `ticket-files`، `banner-assets`، نسخهٔ فعلی app، `.env.local`، تنظیمات WinSW، proxy و تنظیمات IIS نسخه بگیرید. بکاپ‌های SQL و فایل باید به یک نقطهٔ توقف نوشتن تعلق داشته باشند.

## ۳. آماده‌سازی برنامه و تنظیمات

در staging بسته، پس از تطبیق manifest، متغیرهای واقعی همان نصب را به‌صورت حفاظت‌شده در اختیار نسخهٔ جدید قرار دهید. تنظیمات فعال SQL، OTP، ملی‌پیامک، کلیدها و DNS قبلی را نگه دارید. URL عمومی برای این نصب `SITE_URL=https://chapgiti.ir` و مقدار لازم برای انتشار عمومی `INDEXING_ENABLED=true` است. هر دو را پیش از فعال‌کردن عمومی با مقادیر تأییدشده مقایسه کنید.

```powershell
node.exe .\scripts\initialize-frontend.mjs
if ($LASTEXITCODE -ne 0) { throw 'Frontend initialization failed' }
node.exe .\scripts\initialize-frontend.mjs --check
if ($LASTEXITCODE -ne 0) { throw 'Frontend installation check failed' }
```

- دسترسی حساب واقعی API/WinSW (در نصب مرجع `NT AUTHORITY\LOCAL SERVICE`) به app فقط در حد خواندن/اجرا و به data و محل موقت خصوصی در حد نوشتن/تغییر باشد. ACL پوشه‌های uploads، ticket-files، cache، logs و محل موقت ASP.NET/Chromium را با همان هویت بیازمایید. مسیرهای خصوصی بیرون از web root بمانند. فضای آزاد برای multipart هم‌زمان، فایل‌های موقت و پروفایل PDF را بررسی کنید.
- مرورگر Chrome/Edge موجود روی ماشین باید با حساب سرویس و پروفایل موقت خصوصی اجرا شود. در صورت نیاز مسیر مطلق آن را با `Reports__ChromiumPath` بدهید. گزارش از فونت محلی وزیرمتن استفاده می‌کند. یک PDF خالی و یک PDF چندصفحه‌ای را با همان حساب باز و چاپ کنید. سیاست اسکن بدافزار و نسخهٔ امضای آن را با مسئول سرور بررسی کنید.

## ۴. سقف انتقال و مسیرهای شبکه

| لایه | مقدار یا کنترل |
|---|---|
| سیاست خدمت/API | حداکثر ۳ فایل، هر فایل ۱۰۰ MiB برابر ۱۰۴٬۸۵۷٬۶۰۰ بایت، مجموع محتوای فایل ۳۰۰ MiB |
| درخواست multipart | ۳۰۱ MiB برابر ۳۱۵٬۶۲۱٬۳۷۶ بایت با سربار فرم |
| IIS | مقدار `system.webServer/security/requestFiltering/requestLimits/maxAllowedContentLength` در محدودهٔ سایت چاپ گیتی |
| Next.js | `experimental.proxyClientMaxBodySize` و عبور جریانی بدنه و Content-Type دارای boundary در مسیر API |
| ASP.NET Core | سقف بدنهٔ Kestrel و `FormOptions.MultipartBodyLengthLimit` هماهنگ با مقدار درخواست. `Uploads__MaxFileBytes` می‌تواند حد سخت‌گیرانه‌تری برای هر فایل تعیین کند |
| لایهٔ بالادست | سقف بدنه، timeout آپلود، WebSocket Upgrade و fallback را در ARR و هر CDN موجود امتحان کنید |

قواعد اختصاصی IIS را با `deploy/iis/web.config` همان نسخه تطبیق دهید. مسیرهای `/api/realtime/{customer|admin}/{notifications|support}` و negotiate باید پیش از catch-all به ۵۱۰۰ برسند. سایر مسیرها از Next روی ۳۰۰۰ عبور می‌کنند. روی HTTPS پاسخ ۱۰۱ WebSocket، دریافت پیام پس از reconnect و fallback در مرورگر را بیازمایید. برای عیب‌یابی آپلود، وضعیت HTTP و `X-Request-Id` را نگه دارید. اگر IIS درخواست را پیش از API رد کند، status/substatus IIS، زمان و اندازهٔ درخواست را بررسی کنید.

## ۵. تغییر schema و فعال‌کردن نسخه

آخرین migration این مجموعه `20261126154834_OrderServiceUploads` است. عرض MIME پیوست از ۳۲ به ۱۲۸ می‌رسد و در کاتالوگ ذخیره‌شده، جزوه با شناسهٔ پایدار یک‌بار افزوده می‌شود. تداخل slug/alias یا JSON ناسالم موجب توقف است. در محیطی که این migration ثبت شده، ابتدا نتیجهٔ preflight و schema را بررسی کنید. بازطراحی Admin V2 به migration دیگری نیاز ندارد.

۱. پس از تأیید مقصد، بکاپ و **فهرست دقیق معوق‌ها**، فقط هنگام وجود migration مصوب در staging بستهٔ تازه ابزار رسمی را اجرا کنید. `NODE_ENV` و مسیر تنظیمات باید متعلق به محیط مورد تأیید عملیات باشند. ابزار تمام معوق‌های همان نسخه را به ترتیب اجرا می‌کند.

```powershell
node.exe .\scripts\db-setup.mjs
if ($LASTEXITCODE -ne 0) { throw 'Migration failed; inspect history before retry' }
node.exe .\scripts\check-deploy.mjs C:\Giti\data
if ($LASTEXITCODE -ne 0) { throw 'Deployment preflight failed' }
```

۲. history را دوباره بخوانید. عرض `COL_LENGTH(N'dbo.Ticket_Attachments',N'mime')` باید ۱۲۸ شود. شمارش و مقادیر تاریخی، نسخه‌های تعرفه، شش مقاله، کلید فایل‌ها و یکتایی `booklet-printing` را با snapshot مقایسه کنید. باقیماندهٔ معوق باید صفر باشد.

۳. ریشهٔ نسخهٔ تأییدشده را در حالی که نویسنده‌ها متوقف‌اند جایگزین کنید. داده و تنظیمات خصوصی نصب و مشخصات اجرای WinSW را حفظ کنید. دست‌کاری سایت یا app pool دیگری لازم نیست. نام و مسیر executable سرویس را دوباره کنترل و فقط `GitiNode` را راه‌اندازی کنید.

۴. ابتدا `http://127.0.0.1:5100/health` و `http://127.0.0.1:3000`، سپس مسیر نهایی HTTPS، فرم ورود مستقل، تعرفهٔ قطع، محاسبه، داشبورد، تیکت، دانلود و گزارش PDF را کنترل کنید. با حساب UAT مجاز، نگه‌داری فایل و read/unread را بسنجید. روی دامنهٔ عمومی canonical، robots و sitemap را با فهرست واقعی URLهای منتشرشده مقایسه کنید. مسیر خصوصی باید noindex بماند. نتیجه را پیش از بازکردن نوشتن برای عموم ثبت کنید.

## ۶. بازگشت و تطبیق فایل‌ها

اگر فعال‌سازی موفق نشد، ورودی نوشتنی را ببندید و زمان، نسخه و شناسهٔ خطا را ثبت کنید. نسخهٔ قبلی app، پراکسی و تنظیمات را نگه دارید. ابتدا سازگاری باینری قبلی با history، خدمت جزوه و MIMEهای طولانی را در staging بررسی کنید. Down برای دادهٔ MIME طولانی خطا می‌دهد. برای برگشت داده‌دار، SQL و فایل‌های خصوصی هم‌زمان را به محیط ایزوله بازگردانید، نوشته‌های بعد از نقطهٔ بکاپ را شناسایی و روش حفظ آن‌ها را با مالک تأیید کنید.

برای بررسی وقفهٔ فرایند میان نوشتن فایل و پاسخ commit، پس از توقف نویسنده‌ها دو inventory پایدار بگیرید. کلید نسبی در `uploads` را با `dbo.Files.object_key` و نام فایل در `ticket-files` را با `dbo.Ticket_Attachments.id` مقایسه کنید. فقط اختلاف‌ها و هش‌ها را خصوصی ثبت کنید. اگر ردیفی فایل ندارد از نسخهٔ پشتیبان هم‌زمان آن را بررسی کنید. برای فایل بدون ردیف، نتیجهٔ نهایی تراکنش، بکاپ و تکرار inventory را کنترل کنید. این مقایسه خواندنی است. حذف فیزیکی احتمالی نیازمند بررسی و مجوز مستقل است.

## کنترل عملیاتی همین نسخه

### تطبیق مقصد و نسخه‌ها

روی staging همسان و سپس در پنجرهٔ مجاز سرور، خروجی فرمان‌های زیر را در پروندهٔ استقرار ثبت کنید. مسیر واقعی executable سرویس را از WinSW XML خصوصی بخوانید. نسخهٔ `node` کاربر تعاملی ممکن است متفاوت باشد. نسخهٔ x64 بین `24.15.0` (شامل) و `25.0.0` (غیرشامل) لازم است. بک‌اند بسته از .NET 10 به‌صورت `win-x64 self-contained` استفاده می‌کند. WinSW مورد انتظار پروژه x64 نسخهٔ ۲٫۱۲٫۰ است.

```powershell
Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,OSArchitecture
Get-CimInstance Win32_Service -Filter "Name='GitiNode'" | Select-Object State,StartName,PathName
& 'C:\Program Files\nodejs\node.exe' -p "process.version + ' ' + process.arch"
& "$env:windir\System32\inetsrv\appcmd.exe" list modules | Select-String 'RewriteModule|ApplicationRequestRouting|RequestFilteringModule|WebSocketModule'
& "$env:windir\System32\inetsrv\appcmd.exe" list config 'Giti' /section:system.webServer/security/requestFiltering
& "$env:windir\System32\inetsrv\appcmd.exe" list config /section:system.webServer/proxy
```

از ریشهٔ بستهٔ تأییدشده، با متغیر خصوصی اتصال و نام دقیق instance که مستقل از آن تطبیق داده‌اید، ابتدا فرمان `Before` و بعد از backup و runner رسمی، فرمان `After` را اجرا کنید. هیچ مقدار اتصال یا رمز را در لاگ قرار ندهید. این دو فرمان خواندنی هستند. روی SQL Server 2025 Express انتظار نسخهٔ اصلی ۱۷، EngineEdition برابر ۴، دیتابیس ONLINE با compatibility level برابر ۱۷۰ و مجوز مشاهدهٔ metadata وجود دارد. restore یک دیتابیس قدیمی ممکن است compatibility قبلی را حفظ کند. در این وضعیت تغییر سطح سازگاری تصمیم مستقلی برای staging است.

```powershell
.\deploy\sql\check-target.ps1 -ExpectedServer $verifiedSqlInstance -Phase Before
# پس از بکاپ و آزمون restore، یک بار runner رسمی بخش ۵ را اجرا کنید
.\deploy\sql\check-target.ps1 -ExpectedServer $verifiedSqlInstance -Phase After
```

`Before` پیشوند تاریخچه و checksumها را می‌سنجد. برخورد شناسه، slug یا alias جزوه و کاتالوگ JSON نامعتبر نیازمند بررسی هستند. `After` علاوه بر تکمیل history، عرض و nullability ستون MIME، ایمیل مؤثر مدیر و ایندکس یکتای آن و در کاتالوگ سفارشی فعال‌بودن مسیر عمومی جزوه را کنترل می‌کند. ترتیب کامل migrationها در [گزارش آمادگی](ADMIN-V2-RELEASE-READINESS-FA.md) آمده است.

### ظرفیت آپلود و اثبات با هویت سرویس

- در دو الگوی HTTP و HTTPS سقف بدنه برای همین سایت `315621376` بایت است. سه فایل `104857600` بایتی جمعاً `314572800` بایت هستند و `1048576` بایت برای فیلدهای فرم و مرزهای multipart باقی می‌ماند. رسیدن به سقف aggregate مستقل از حد هر فایل است. مقدار مؤثر وراثت IIS و سقف WAF/CDN باید با همین درخواست آزمایش شود. در پاسخ ردشده توسط IIS، module و substatus را بخوانید. در IIS Express این آزمون `413.1` بود. [مستند Microsoft IIS](https://learn.microsoft.com/en-us/iis/configuration/system.webserver/security/requestfiltering/requestlimits/)
- انتقال ۳۰۰ MiB در لینک ۱۰ مگابیت‌برثانیه حدود ۲۵۲ ثانیه و در لینک ۵ مگابیت‌برثانیه حدود ۵۰۴ ثانیه طول می‌کشد، بدون احتساب پردازش. timeout خواندن درخواست Node، ARR، پراکسی بالادست و شبکهٔ مقصد را جداگانه ثبت و با نرخ وعده‌داده‌شده آزمایش کنید. ۳۰۰ ثانیه مقدار پیش‌فرض `requestTimeout` در API HTTP نود ۲۴ است. این مقدار، deadline تضمین‌شدهٔ Next یا کل زنجیره نیست. timeout سرویس WinSW هنگام stop برای زمان آپلود استفاده نمی‌شود. سایت‌های دیگر ممکن است از تنظیمات server-wide در ARR استفاده کنند. [مستند Node HTTP](https://nodejs.org/docs/latest-v24.x/api/http.html#serverrequesttimeout) · [عیب‌یابی timeout در ARR](https://learn.microsoft.com/en-us/troubleshoot/developer/webapps/iis/application-request-routing/troubleshooting-502-errors-in-arr)
- HTML/JS روی ۳۰۰۰ و API روی ۵۱۰۰ فقط از loopback در دسترس باشند. مسیرهای آپلود از راه route handler در Next بدنه را stream می‌کنند. `proxyClientMaxBodySize` گزینهٔ آزمایشی مربوط به buffering در Next Proxy است. پذیرش نهایی را با سقف Kestrel، multipart و سیاست هر فایل بسنجید. [مستند Next.js](https://nextjs.org/docs/app/api-reference/config/next-config-js/proxyClientMaxBodySize)
- `ASPNETCORE_TEMP` را در محیط واقعی فرایند API به یک پوشهٔ خصوصی خارج از web root بدهید و پیش از start وجودش را بررسی کنید. فایل‌های بزرگ فرم از آستانهٔ پیش‌فرض ۶۴ KiB به دیسک موقت می‌روند. هر فایل ۱۰۰ MiB جداگانه برای تشخیص ساختار بررسی و سپس از فرم موقت به فایل خصوصی کپی می‌شود. دسترسی مؤثر LocalService به app و باینری‌ها خواندن/اجرا، به فایل محیط خواندن و به temp، data، uploads، ticket-files، logs و cache در محدودهٔ لازم Modify باشد. با همان حساب سرویس یک فایل مصنوعی را ارسال و دانلود کنید و temp را پس از تکمیل و قطع اتصال پایش کنید. [راهنمای آپلود ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/mvc/models/file-uploads?view=aspnetcore-10.0)
- برای هر انتقال هم‌زمان، تا ۳۰۰ MiB موقت و ۳۰۰ MiB فایل خصوصی نهایی را در برنامهٔ ظرفیت لحاظ کنید. بکاپ، فضای SQL و log، فایل‌های موجود، پروفایل PDF، حاشیهٔ سیستم و حجم درخواست‌های هم‌زمان نیز به این مقدار اضافه می‌شوند. سقف حافظه یا تعداد کاربر پشتیبانی‌شده را از یک اجرای محلی استنتاج نکنید. در staging با فایل‌های مصنوعی، درخواست موفق، بیش‌ازحد، قطع انتقال و دو انتقال هم‌زمان را از کل مسیر HTTPS اجرا کنید. حجم باقی‌مانده، Working Set و تأخیر صدک ۹۵ را ثبت کنید.
- هنگام backup از نام تازه با timestamp، `COPY_ONLY, CHECKSUM` و `RESTORE VERIFYONLY ... WITH CHECKSUM` استفاده کنید. پیش از ارتقای عمومی، همان backup و snapshot هم‌زمان فایل‌های خصوصی را در staging بازیابی کنید. روی نسخهٔ بازیابی‌شده سلامت فایل‌های ارجاع‌داده‌شده و ورود مستقل را کنترل کنید. فقط پس از این تمرین و ثبت نسخهٔ قبلی، مسیر سوییچ را باز کنید.

### کنترل سلامت و بازگشت

روی staging از حساب‌های مصنوعی استفاده کنید. برای سایت عمومی، تطبیق `SITE_URL=https://chapgiti.ir` و `INDEXING_ENABLED=true` در محیط واقعی فرایند الزامی است. در staging خصوصی مقدار indexing را false نگه دارید. پس از سوییچ، health داخلی، HTTPS، robots، canonical همهٔ URLهای sitemap، شش مقاله و جزوه را بخوانید. صفحات خصوصی باید noindex یا مقصد ورودی با noindex بدهند. پاسخ WebSocket ۱۰۱، fallback، unread، ارسال و دریافت تیکت، دانلود مجاز، قیمت یک فیکسچر تعرفه و PDF نهایی را با نتیجهٔ ثبت‌شدهٔ staging مقایسه کنید.

در صورت شکست، ورودی نوشتنی را متوقف کنید. باینری قبلی ممکن است EF history جدید را به‌عنوان `MIGRATION_HISTORY` رد کند، حتی وقتی DDL افزایشی بوده است. بازگشت فقط باینری را پیشاپیش روی کپی تمرین کنید. اگر سازگار نبود، نسخهٔ قبلی برنامه، SQL، فایل‌های خصوصی و تنظیمات هم‌زمان باید باهم بازیابی شوند. نوشته‌ها و فایل‌های بعد از نقطهٔ بکاپ را پیش از هر بازگردانی نگه دارید و دربارهٔ بازپخش با مالک تصمیم بگیرید. Down مهاجرت آخر مقادیر MIME بلندتر از ۳۲ بایت را با ۵۱۱۳۶ متوقف می‌کند و محتوای مدیریت‌شدهٔ جزوه را نگه می‌دارد. حذف فایل یا بازنویسی رکوردهای زنده بخشی از این بررسی نیست.

[راهنمای نصب و قرارداد سرویس ویندوز](WINDOWS-SERVER-INSTALL-FA.md) · [قرارداد مدارک و ویرایش سفارش](ORDER-MANAGEMENT-UPGRADE-FA.md) · [تاریخچه و runner رسمی دیتابیس](DATABASE-MIGRATION-FA.md)
