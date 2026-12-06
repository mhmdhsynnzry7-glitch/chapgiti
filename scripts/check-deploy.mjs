import path from "node:path";
const {environment,cli}=await import("./dotnet-runtime.mjs");
environment(false);
const configured = process.env.SITE_URL;
if (!configured) throw new Error("Set SITE_URL in .env.local");
const url = new URL(configured);
const allowedProtocol = url.protocol === "https:" || (url.protocol === "http:" && process.env.ALLOW_HTTP === "true");
if (!allowedProtocol || url.username || url.password || url.pathname !== "/" || url.search || url.hash || configured.endsWith("/"))
  throw new Error("SITE_URL must be an HTTPS origin, or HTTP with ALLOW_HTTP=true, without a trailing slash.");
if (!process.env.DATA_DIR || !path.isAbsolute(process.env.DATA_DIR)) throw new Error("Production DATA_DIR must be absolute.");
const expected = process.argv[2];
if (expected && path.resolve(expected).toLowerCase() !== path.resolve(process.env.DATA_DIR).toLowerCase())
  throw new Error("DataDirectory must match DATA_DIR in .env.local.");
if (!process.env.SQLSERVER_CONNECTION_STRING && !process.env.ConnectionStrings__SqlServer)
  throw new Error("Set SQLSERVER_CONNECTION_STRING for production.");
await cli(["--check"],environment(false));
if (process.env.SMS_ENABLED === "true") {
  const consoleKey = process.env.MELIPAYAMAK_CONSOLE_API_KEY?.trim() ?? "";
  if (!/^[a-zA-Z0-9_-]{16,256}$/.test(consoleKey))
    throw new Error("Set MELIPAYAMAK_CONSOLE_API_KEY for Console Shared SMS.");
  for (const template of ["ORDER_CREATED", "QUOTE_ISSUED", "CORRECTION_REQUESTED", "TERMS_ISSUED", "CUSTOMER_ACTION", "ORDER_READY", "ORDER_REJECTED"]) {
    const key = "MELIPAYAMAK_BODY_ID_" + template;
    const value = process.env[key] ?? "";
    if (!/^[0-9]+$/.test(value) || Number(value) < 1 || Number(value) > 2147483647)
      throw new Error("Set a valid positive integer for " + key + ".");
  }
}
console.log("Production SQL Server, ASP.NET Core and admin account verified.");
