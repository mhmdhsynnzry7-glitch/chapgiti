// Run on a Windows machine with its localhost development certificate already trusted.
import assert from "node:assert/strict";
import { once } from "node:events";
import { existsSync, readFileSync } from "node:fs";
import { createServer, get } from "node:https";
import { localAcceptanceTls } from "../../scripts/notification-acceptance-tls.mjs";

const tls = localAcceptanceTls();
try {
  const cert = readFileSync(tls.cert);
  const server = createServer({cert, key:readFileSync(tls.key)}, (_, res) => res.end("localhost"));
  server.listen(0, "127.0.0.1");
  try {
    await once(server, "listening");
    const result = await new Promise((resolve, reject) => {
      get({hostname:"127.0.0.1", servername:"localhost", port:server.address().port, ca:cert}, res => {
        res.resume();
        res.on("end", () => resolve(res.statusCode));
      }).on("error", reject);
    });
    assert.equal(result, 200);
  } finally { await new Promise(resolve => server.close(resolve)); }
} finally { tls.dispose(); }
assert.equal(existsSync(tls.key) || existsSync(tls.cert), false);
console.log("Trusted localhost TLS handshake and private export cleanup passed.");
