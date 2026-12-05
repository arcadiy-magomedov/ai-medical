const encoder = new TextEncoder();
const decoder = new TextDecoder();

export function base64UrlEncode(bytes) {
  const arr = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  let binary = "";
  for (let i = 0; i < arr.length; i += 1) {
    binary += String.fromCharCode(arr[i]);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

export function base64UrlDecode(b64url) {
  const normalized = String(b64url).replace(/-/g, "+").replace(/_/g, "/");
  const padLen = (4 - (normalized.length % 4)) % 4;
  const padded = normalized + "=".repeat(padLen);
  const binary = atob(padded);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) {
    out[i] = binary.charCodeAt(i);
  }
  return out;
}

export function randomBase64Url(byteLength) {
  const buf = new Uint8Array(byteLength);
  crypto.getRandomValues(buf);
  return base64UrlEncode(buf);
}

async function importHkdfMasterKey(bootKeyB64) {
  const rawIkm = base64UrlDecode(bootKeyB64);
  return crypto.subtle.importKey("raw", rawIkm, "HKDF", false, ["deriveBits", "deriveKey"]);
}

export async function deriveClientCapabilityTokenB64(mailboxId, bootKeyB64) {
  const ikm = await importHkdfMasterKey(bootKeyB64);
  const salt = base64UrlDecode(mailboxId);
  const bits = await crypto.subtle.deriveBits(
    {
      name: "HKDF",
      hash: "SHA-256",
      salt: salt,
      info: encoder.encode("aimed-ui-v2:relay-cap")
    },
    ikm,
    256
  );
  return base64UrlEncode(new Uint8Array(bits));
}

async function deriveAesGcmKey(mailboxId, bootKeyB64, infoText, usages) {
  const ikm = await importHkdfMasterKey(bootKeyB64);
  const salt = base64UrlDecode(mailboxId);
  return crypto.subtle.deriveKey(
    {
      name: "HKDF",
      hash: "SHA-256",
      salt: salt,
      info: encoder.encode(infoText)
    },
    ikm,
    { name: "AES-GCM", length: 256 },
    false,
    usages
  );
}

async function sealJson(aesKey, aadText, payloadObj) {
  const nonce = new Uint8Array(12);
  crypto.getRandomValues(nonce);
  const plaintext = encoder.encode(JSON.stringify(payloadObj));
  const aad = encoder.encode(aadText);
  const cipherBuf = await crypto.subtle.encrypt(
    { name: "AES-GCM", iv: nonce, additionalData: aad, tagLength: 128 },
    aesKey,
    plaintext
  );
  return {
    nonceB64: base64UrlEncode(nonce),
    ciphertextB64: base64UrlEncode(new Uint8Array(cipherBuf))
  };
}

async function openJson(aesKey, nonceB64, ciphertextB64, aadText) {
  const nonce = base64UrlDecode(nonceB64);
  const cipherBytes = base64UrlDecode(ciphertextB64);
  const aad = encoder.encode(aadText);
  const plainBuf = await crypto.subtle.decrypt(
    { name: "AES-GCM", iv: nonce, additionalData: aad, tagLength: 128 },
    aesKey,
    cipherBytes
  );
  return JSON.parse(decoder.decode(new Uint8Array(plainBuf)));
}

export async function createE2eeSessionKeys(mailboxId, bootKeyB64) {
  const clientCapB64 = await deriveClientCapabilityTokenB64(mailboxId, bootKeyB64);
  const c2sKey = await deriveAesGcmKey(mailboxId, bootKeyB64, "aimed-ui-v2:c2s-aead", ["encrypt"]);
  const localQueueKey = await deriveAesGcmKey(mailboxId, bootKeyB64, "aimed-ui-v2:local-queue", ["encrypt", "decrypt"]);

  return {
    mailboxId,
    clientCapB64,
    async encryptOpenFrame(launchNonceB64, rawTelegramInitData) {
      const aad = `aimed-ui-v2|open|${mailboxId}|${launchNonceB64}`;
      const sealed = await sealJson(c2sKey, aad, { rawTelegramInitData });
      return {
        launchNonceB64,
        nonceB64: sealed.nonceB64,
        ciphertextB64: sealed.ciphertextB64
      };
    },
    async decryptSurfaceFrame(launchNonceB64, surfaceFrame) {
      const s2cKey = await deriveAesGcmKey(
        mailboxId,
        bootKeyB64,
        `aimed-ui-v2:s2c-aead|${launchNonceB64}`,
        ["decrypt"]
      );
      const aad = `aimed-ui-v2|s2c|${mailboxId}|${launchNonceB64}|${surfaceFrame.surfaceRev}`;
      return openJson(s2cKey, surfaceFrame.nonceB64, surfaceFrame.ciphertextB64, aad);
    },
    async encryptEventFrame(seq, eventKind, delta, rawTelegramInitData) {
      const aad = `aimed-ui-v2|c2s|${mailboxId}|${seq}`;
      const sealed = await sealJson(c2sKey, aad, { eventKind, delta, rawTelegramInitData });
      return {
        seq,
        nonceB64: sealed.nonceB64,
        ciphertextB64: sealed.ciphertextB64
      };
    },
    async encryptLocalQueueEntry(seq, entryObj) {
      const aad = `${mailboxId}|${seq}`;
      return sealJson(localQueueKey, aad, entryObj);
    },
    async decryptLocalQueueEntry(seq, sealedEntry) {
      const aad = `${mailboxId}|${seq}`;
      return openJson(localQueueKey, sealedEntry.nonceB64, sealedEntry.ciphertextB64, aad);
    }
  };
}
