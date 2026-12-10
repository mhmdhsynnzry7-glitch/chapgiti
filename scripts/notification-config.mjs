import { existsSync, readFileSync } from "node:fs";
import path from "node:path";
import { workerPublicKey } from "../frontend/lib/pushfa-worker.mjs";

const templates = ["NEW_ORDER", "QUOTE", "CORRECTION", "FINAL_TERMS", "CUSTOMER_ACTION", "ORDER_READY", "ORDER_REJECTED"];

const developmentDefaults = Object.freeze({NOTIFICATIONS_PROVIDER_MODE:"Mock",
  NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY:"false",NOTIFICATIONS_ALLOW_LIVE_TESTS:"false",SMS_ENABLED:"false",OTP_ENABLED:"false"});

export function developmentDelivery(env) {
  return {...developmentDefaults, ...env};
}

export function wantsLocalLive(env) {
  return env.NOTIFICATIONS_PROVIDER_MODE?.trim().toLowerCase() === "live"
    && env.NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY?.toLowerCase() === "true"
    && env.NOTIFICATIONS_ALLOW_LIVE_TESTS?.toLowerCase() === "true";
}

export function localPushWorkerMatches(root, env) {
  const file = path.join(root, "frontend/public/pushfa-messaging-sw.js");
  const key = env.PUSHFA_API_PUBLIC_KEY?.trim();
  return Boolean(key && env.PUSHFA_API_PRIVATE_KEY?.trim() && existsSync(file)
    && workerPublicKey(readFileSync(file, "utf8")) === key);
}

export function verifyNotificationConfig(root, env, { development = false } = {}) {
  const mode = (env.NOTIFICATIONS_PROVIDER_MODE ?? "Disabled").toLowerCase();
  const external = env.NOTIFICATIONS_ALLOW_EXTERNAL_DELIVERY?.toLowerCase() === "true";
  if (!["disabled", "mock", "live"].includes(mode) || (!development && mode === "mock"))
    throw Error("Set a valid NOTIFICATIONS_PROVIDER_MODE for this environment.");
  if (!development && mode === "live" && external) {
    if (env.SMS_ENABLED?.toLowerCase() === "true") {
      if (!/^[a-zA-Z0-9_-]{16,256}$/.test(env.MELIPAYAMAK_NOTIFICATION_API_KEY?.trim() ?? ""))
        throw Error("Set MELIPAYAMAK_NOTIFICATION_API_KEY for Console Shared SMS.");
      for (const template of templates) {
        const name = "MELIPAYAMAK_BODY_ID_" + template;
        const id = env[name] ?? "";
        if (!/^[0-9]+$/.test(id) || Number(id) < 1 || Number(id) > 2147483647)
          throw Error("Set a valid positive integer for " + name + ".");
      }
    }
    const publicKey = env.PUSHFA_API_PUBLIC_KEY?.trim();
    const privateKey = env.PUSHFA_API_PRIVATE_KEY?.trim();
    if (publicKey || privateKey) {
      if (!publicKey || !privateKey) throw Error("Pushfa requires both configured API key fields.");
      const runtimeFolder = ["frontend", "frontend/publish", "frontend/.next/standalone"]
        .map(folder => path.join(root, folder))
        .find(folder => existsSync(path.join(folder, "server.js")));
      const workerPath = path.join(runtimeFolder ?? path.join(root, "frontend"), "public", "pushfa-messaging-sw.js");
      if (!existsSync(workerPath) || workerPublicKey(readFileSync(workerPath, "utf8")) !== publicKey)
        throw Error("Install the official Pushfa service worker matching PUSHFA_API_PUBLIC_KEY in the active frontend public directory.");
    }
  }
}
