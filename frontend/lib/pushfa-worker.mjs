// The per-service file downloaded from Pushfa is a classic worker importing this SDK.
export function workerPublicKey(source) {
  const match = /^\s*importScripts\(\s*(["'])([^'"]+)\1\s*\)\s*;?\s*$/.exec(source);
  if (!match) return null;
  let url;
  try {
    url = new URL(match[2]);
  } catch {
    return null;
  }
  if (url.origin !== "https://sdk.pushfa.com" || url.pathname !== "/dynamic-v2.js"
      || url.username || url.password || url.hash || Array.from(url.searchParams.keys()).length !== 1) return null;
  const key = url.searchParams.get("api_public_key");
  return key && !/\s/.test(key) && key !== "YOUR_PUBLIC_KEY" ? key : null;
}
