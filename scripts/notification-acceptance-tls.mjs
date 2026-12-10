import { execFileSync } from "node:child_process";
import { X509Certificate, createPrivateKey } from "node:crypto";
import { mkdirSync, mkdtempSync, readFileSync, rmdirSync, unlinkSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

// Use the current Windows user's trusted ASP.NET development certificate.
// Only its short-lived export is handed to Next. Never fall back to HTTP.
export function localAcceptanceTls(sessionDirectory) {
  if (process.platform !== "win32") throw Error("Notification acceptance requires the Windows LocalDB profile.");
  const directory = sessionDirectory ?? mkdtempSync(path.join(tmpdir(), "chapgiti-local-tls-"));
  if (sessionDirectory) mkdirSync(directory);
  const cert = path.join(directory, "localhost.pem");
  const key = path.join(directory, "localhost.key");
  const dispose = () => {
    for (const file of [cert, key]) {
      try { unlinkSync(file); } catch (error) { if (error.code !== "ENOENT") throw error; }
    }
    rmdirSync(directory);
  };
  try {
    const opts = { windowsHide: true, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] };
    const sid = execFileSync("whoami.exe", ["/user", "/fo", "csv", "/nh"], opts).match(/S-1-[0-9-]+/i)?.[0];
    if (!sid) throw Error("Windows account could not be identified.");
    execFileSync("icacls.exe", [directory, "/inheritance:r", "/grant:r", "*"+sid+":(OI)(CI)F"], opts);
    execFileSync("dotnet", ["dev-certs", "https", "--trust", "--format", "PEM", "--no-password", "--export-path", cert], opts);
    const leaf = new X509Certificate(readFileSync(cert));
    if (!leaf.checkHost("localhost") || !leaf.checkPrivateKey(createPrivateKey(readFileSync(key))) ||
        Date.parse(leaf.validTo) <= Date.now() || Date.parse(leaf.validFrom) > Date.now()) throw Error("Invalid localhost certificate.");
    execFileSync("dotnet", ["dev-certs", "https", "--check", "--trust"], opts);
    return { cert, key, dispose, coversLoopbackIp: Boolean(leaf.checkIP("127.0.0.1")) };
  } catch {
    dispose();
    throw Error("Unable to prepare a trusted localhost development certificate. Complete the Windows trust prompt and retry.");
  }
}
