import { spawn } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseEnv } from "node:util";
import { buildBackend, cli, command, frontendEnvironment, stop } from "./dotnet-runtime.mjs";
import { workerPublicKey } from "../frontend/lib/pushfa-worker.mjs";

const root = fileURLToPath(new URL("../", import.meta.url));
process.chdir(root);
const connection = String.raw`Server=(localdb)\ChapGitiNotificationAcceptance;Database=ChapGiti_NotificationAcceptance;Integrated Security=true;Encrypt=false;Connect Timeout=10`;
const site = "https://localhost:3410";
const backend = "http://127.0.0.1:5410";

async function main() {
  if (process.argv.slice(2).some(arg=>arg !== "--check" && !arg.startsWith("--channel="))) throw Error("Unknown acceptance option.");
  const local = {...parseEnv(readFileSync(path.join(root,".env.local"),"utf8")), ...process.env};
  const selected = process.argv.find(arg=>arg.startsWith("--channel="))?.slice(10) ?? "all";
  if (!["all","otp","sms","push"].includes(selected)) throw Error("Use --channel=all, otp, sms or push.");
  const sms=selected==="all" || selected==="sms", push=selected==="all" || selected==="push", otp=selected==="all" || selected==="otp";
  const problems = [];
  if ((otp || sms) && !/^09[0-9]{9}$/.test(local.NOTIFICATIONS_ACCEPTANCE_PHONE ?? "")) problems.push("NOTIFICATIONS_ACCEPTANCE_PHONE");
  if (push && !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(local.NOTIFICATIONS_ACCEPTANCE_SUBSCRIBER_ID ?? "")) problems.push("NOTIFICATIONS_ACCEPTANCE_SUBSCRIBER_ID");
  for (const key of [...(otp?["MELIPAYAMAK_CONSOLE_API_KEY"]:[]),...(sms?["MELIPAYAMAK_NOTIFICATION_API_KEY"]:[]),...(push?["PUSHFA_API_PRIVATE_KEY","PUSHFA_API_PUBLIC_KEY"]:[])])
    if (!local[key]?.trim()) problems.push(key);
  for (const name of ["NEW_ORDER","QUOTE","CORRECTION","FINAL_TERMS","CUSTOMER_ACTION","ORDER_READY","ORDER_REJECTED"])
    if (sms && !/^[1-9][0-9]*$/.test(local["MELIPAYAMAK_BODY_ID_"+name] ?? "")) problems.push("MELIPAYAMAK_BODY_ID_"+name);
  if (otp && local.NOTIFICATIONS_ACCEPTANCE_OTP_KEY_ROTATED !== "true") problems.push("NOTIFICATIONS_ACCEPTANCE_OTP_KEY_ROTATED");
  for (const key of ["NOTIFICATIONS_ACCEPTANCE_HTTPS_KEY","NOTIFICATIONS_ACCEPTANCE_HTTPS_CERT"])
    if (!local[key] || !path.isAbsolute(local[key]) || !existsSync(local[key])) problems.push(key);
  const worker = path.join(root,"frontend/public/pushfa-messaging-sw.js");
  if (push && (!existsSync(worker) || workerPublicKey(readFileSync(worker,"utf8")) !== local.PUSHFA_API_PUBLIC_KEY)) problems.push("PUSHFA_WORKER_KEY_MISMATCH");
  if (problems.length) throw Error("Acceptance configuration: "+problems.join(", "));
  const env = {...local, DOTNET_ENVIRONMENT:"NotificationAcceptance", ASPNETCORE_ENVIRONMENT:"NotificationAcceptance",
    ASPNETCORE_URLS:backend, DOTNET_API_URL:backend, Site__Url:site, SITE_URL:site, Site__TrustProxy:"false",
    ConnectionStrings__SqlServer:connection, SQLSERVER_CONNECTION_STRING:connection, AllowedHosts:"localhost;127.0.0.1",
    Storage__Root:path.join(root,".qa","notification-acceptance","storage"),
    NOTIFICATIONS_PROVIDER_MODE:"Live", NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY:"true", NOTIFICATIONS_ALLOW_LIVE_TESTS:"true",
    PUSHFA_API_PRIVATE_KEY:push?local.PUSHFA_API_PRIVATE_KEY:"", MELIPAYAMAK_NOTIFICATION_API_KEY:sms?local.MELIPAYAMAK_NOTIFICATION_API_KEY:"",
    NOTIFICATIONS_VERIFIED_ADMIN_PHONE:sms ? local.NOTIFICATIONS_ACCEPTANCE_PHONE : "",
    SMS_ENABLED:String(sms), OTP_ENABLED:String(otp), OTP_CODE_LENGTH:"4", OTP_LIFETIME_SECONDS:"120",
    Sms__Enabled:String(sms), Otp__Enabled:String(otp), OTP_VERIFICATION_ENABLED:"true", Otp__VerificationEnabled:"true",
    Otp__LifetimeSeconds:"120", Otp__CodeLength:"4", Otp__ApiKey:otp?local.MELIPAYAMAK_CONSOLE_API_KEY:""};
  await buildBackend(true);
  await cli(["--check"],env,{development:true});
  if (process.argv.includes("--check")) { console.log("Acceptance configuration, SQL and schema verified."); return; }
  const api=command(true), children=[];
  let closing;
  const close=()=>closing ??= Promise.all(children.map(stop));
  for (const signal of ["SIGINT","SIGTERM","SIGBREAK"]) process.once(signal,close);
  try {
    children.push(spawn(api.file,api.args,{env,stdio:"inherit",windowsHide:true}));
    children.push(spawn(process.execPath,[path.join(root,"frontend/node_modules/next/dist/bin/next"),"dev","--webpack",
      "--hostname","127.0.0.1","--port","3410","--experimental-https","--experimental-https-key",local.NOTIFICATIONS_ACCEPTANCE_HTTPS_KEY,
      "--experimental-https-cert",local.NOTIFICATIONS_ACCEPTANCE_HTTPS_CERT],{cwd:path.join(root,"frontend"),env:{...frontendEnvironment(env),NODE_ENV:"development",INDEXING_ENABLED:"false"},stdio:"inherit",windowsHide:true}));
    console.log("Acceptance site "+site);
    const code=await Promise.race(children.map(child=>new Promise((resolve,reject)=>{child.once("error",reject);child.once("exit",resolve);})));
    if(code && !closing) process.exitCode=1;
  } finally { await close(); }
}
main().catch(error=>{console.error(error.message);process.exitCode=1;});
