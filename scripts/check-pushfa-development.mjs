import { readFileSync } from "node:fs";
import { parseEnv } from "node:util";
import { fileURLToPath } from "node:url";
import { workerPublicKey } from "../frontend/lib/pushfa-worker.mjs";
import { verifyNotificationConfig } from "./notification-config.mjs";

function check() {
  const root = new URL("../", import.meta.url);
  let local, worker;
  try {
    local = parseEnv(readFileSync(new URL(".env.local", root), "utf8"));
    worker = readFileSync(new URL("frontend/public/pushfa-messaging-sw.js", root), "utf8");
  } catch {
    throw new Error("Cannot read .env.local or frontend/public/pushfa-messaging-sw.js.");
  }
  verifyNotificationConfig(fileURLToPath(root), local, { development: true });
  const key = workerPublicKey(worker);
  if (!key || key !== local.PUSHFA_API_PUBLIC_KEY)
    throw new Error("Official worker and PUSHFA_API_PUBLIC_KEY must match.");
  if (local.NOTIFICATIONS_PROVIDER_MODE !== "Mock" || local.NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY !== "false")
    throw new Error("Development requires NOTIFICATIONS_PROVIDER_MODE=Mock and NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY=false for this check.");
  console.log("PASS Official root worker and configured public key match. Development uses Mock with external delivery disabled.");
}
try {
  check();
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
