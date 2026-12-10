import { spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { appendFileSync, readFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseEnv } from "node:util";
import { buildBackend, cli } from "../../scripts/dotnet-runtime.mjs";
import { acceptanceSmsOrderCode } from "../../scripts/notification-acceptance-fixture.mjs";

const root=fileURLToPath(new URL("../../",import.meta.url));
process.chdir(root);
const instance="ChapGitiNotificationAcceptance", catalog="ChapGiti_NotificationAcceptance";
const server="(localdb)\\"+instance;
function run(exe,args) {
  const result=spawnSync(exe,args,{encoding:"utf8",windowsHide:true});
  if(result.status!==0) throw Error(exe+" failed during isolated SQL preflight.");
  return result.stdout.trim();
}
function sql(db,query) {
  return run("sqlcmd",["-S",server,"-E","-C","-d",db,"-b","-h","-1","-W","-Q","SET NOCOUNT ON; "+query]);
}
async function prepare() {
  if (process.argv.slice(2).join(" ") !== "--authorize-disposable-notifications")
    throw Error("The explicit isolated-fixture option is required.");
  const localFile=path.join(root,".env.local");
  const local=parseEnv(readFileSync(localFile,"utf8"));
  const names=run("sqllocaldb",["info"]).split(/\r?\n/).map(x=>x.trim().toLowerCase());
  if(!names.includes(instance.toLowerCase())) run("sqllocaldb",["create",instance]);
  run("sqllocaldb",["start",instance]);
  const guard = "IF ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1 OR DB_NAME()<>'master' OR EXISTS(SELECT 1 FROM sys.databases WHERE database_id>4 AND name<>N'ChapGiti_NotificationAcceptance') THROW 50000,'Unexpected LocalDB identity',1; ";
  const created=sql("master",guard+"IF DB_ID(N'ChapGiti_NotificationAcceptance') IS NULL BEGIN EXEC(N'CREATE DATABASE [ChapGiti_NotificationAcceptance]'); SELECT 1; END ELSE SELECT 0;");
  if (created!=="0" && created!=="1") throw Error("Unexpected catalog creation result.");
  const env={...process.env,ASPNETCORE_ENVIRONMENT:"NotificationAcceptance",DOTNET_ENVIRONMENT:"NotificationAcceptance",
    MELIPAYAMAK_CONSOLE_API_KEY:local.MELIPAYAMAK_CONSOLE_API_KEY ?? "", Notifications__InitializeOtpReference:"true",
    ASPNETCORE_URLS:"http://127.0.0.1:5410",Site__Url:"https://localhost:3410",
    ConnectionStrings__SqlServer:"Server="+server+";Database="+catalog+";Integrated Security=true;Encrypt=false;Connect Timeout=10",
    Storage__Root:path.join(root,".qa","notification-acceptance","storage"),
    NOTIFICATIONS_PROVIDER_MODE:"Disabled",NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY:"false",NOTIFICATIONS_ALLOW_LIVE_TESTS:"false",
    Otp__Enabled:"false",OTP_VERIFICATION_ENABLED:"true",Sms__Enabled:"false"};
  await buildBackend(true);
  const empty=sql(catalog,"IF DB_NAME()<>N'ChapGiti_NotificationAcceptance' OR ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1 THROW 50000,'Unexpected fixture',1; SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0;")==="0";
  if (empty) {
    let password=local.NOTIFICATIONS_ACCEPTANCE_ADMIN_PASSWORD;
    if (!password) {
      password=randomBytes(30).toString("base64url")+"A!";
      appendFileSync(localFile,"\nNOTIFICATIONS_ACCEPTANCE_ADMIN_PASSWORD="+password+"\n");
    }
    await cli(["--acceptance-init"],env,{development:true,input:password});
  }
  await cli(["--check"],env,{development:true});
  // Only this named synthetic catalog can get the reserved SMS order. It has no customer or deliverable phone.
  sql(catalog, `
    IF ISNULL(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>1 OR DB_NAME()<>N'ChapGiti_NotificationAcceptance'
      OR EXISTS(SELECT 1 FROM sys.databases WHERE database_id>4 AND name<>N'ChapGiti_NotificationAcceptance')
      THROW 50000,'Unexpected SMS fixture target',1;
    SET XACT_ABORT ON;
    BEGIN TRAN;
    IF NOT EXISTS (SELECT 1 FROM dbo.Orders WITH(UPDLOCK,HOLDLOCK) WHERE code='${acceptanceSmsOrderCode}')
      INSERT dbo.Orders (id,code,customer,phone,title,service,spec,estimate,status,created_at,updated_at,workflow_version)
      VALUES ('d17427f6-ec65-44c1-8c85-ed46474d160e','${acceptanceSmsOrderCode}',N'Synthetic SMS test','',N'Synthetic SMS test','book-printing','{}',0,'cancelled',SYSUTCDATETIME(),SYSUTCDATETIME(),2);
    IF NOT EXISTS (SELECT 1 FROM dbo.Orders WHERE code='${acceptanceSmsOrderCode}'
      AND id='d17427f6-ec65-44c1-8c85-ed46474d160e' AND customer_id IS NULL AND phone='')
      THROW 50000,'Unexpected SMS fixture order',1;
    COMMIT;`.replaceAll("\n", " "));
  console.log("Verified synthetic LocalDB, administrator and SMS test order. No provider worker started.");
}
prepare().catch(e=>{console.error(e.message);process.exitCode=1;});
