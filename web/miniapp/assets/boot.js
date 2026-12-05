(function initAiMedBootScrubber(globalObj) {
  "use strict";

  let consumed = false;
  let mailboxId = null;
  let bootKeyB64 = null;

  function scrubFragmentKeys(rawHash, pathname, search) {
    const cleanHash = typeof rawHash === "string" && rawHash.startsWith("#")
      ? rawHash.slice(1)
      : (rawHash || "");

    let extractedM = null;
    let extractedK = null;
    const preservedParts = [];

    if (cleanHash.length > 0) {
      const pairs = cleanHash.split("&");
      for (let i = 0; i < pairs.length; i += 1) {
        const segment = pairs[i];
        if (!segment) {
          continue;
        }
        const eqIdx = segment.indexOf("=");
        const rawKey = eqIdx >= 0 ? segment.slice(0, eqIdx) : segment;
        const rawVal = eqIdx >= 0 ? segment.slice(eqIdx + 1) : "";
        let decodedKey = rawKey;
        try {
          decodedKey = decodeURIComponent(rawKey);
        } catch {
          decodedKey = rawKey;
        }

        if (decodedKey === "m") {
          try {
            extractedM = decodeURIComponent(rawVal);
          } catch {
            extractedM = rawVal;
          }
        } else if (decodedKey === "k") {
          try {
            extractedK = decodeURIComponent(rawVal);
          } catch {
            extractedK = rawVal;
          }
        } else {
          preservedParts.push(segment);
        }
      }
    }

    if (!extractedM && typeof pathname === "string" && pathname.startsWith("/s/")) {
      extractedM = pathname.slice(3).split("/")[0] || null;
    }

    const remainingHash = preservedParts.join("&");
    const rewrittenUrl = (pathname || "/") + (search || "") + (remainingHash ? "#" + remainingHash : "");
    return {
      m: extractedM,
      k: extractedK,
      remainingHash: remainingHash,
      rewrittenUrl: rewrittenUrl
    };
  }

  if (globalObj && globalObj.location) {
    const result = scrubFragmentKeys(
      globalObj.location.hash,
      globalObj.location.pathname,
      globalObj.location.search
    );
    mailboxId = result.m;
    bootKeyB64 = result.k;

    if (globalObj.history && typeof globalObj.history.replaceState === "function") {
      globalObj.history.replaceState(null, "", result.rewrittenUrl);
    } else {
      globalObj.location.hash = result.remainingHash ? "#" + result.remainingHash : "";
    }
  }

  Object.defineProperty(globalObj, "__aimedConsumeBootCredentials", {
    configurable: false,
    enumerable: false,
    writable: false,
    value: function consumeBootCredentialsOnce() {
      if (consumed) {
        return { m: null, k: null };
      }
      consumed = true;
      const snapshot = { m: mailboxId, k: bootKeyB64 };
      mailboxId = null;
      bootKeyB64 = null;
      return snapshot;
    }
  });

  Object.defineProperty(globalObj, "__aimedScrubFragmentForTest", {
    configurable: false,
    enumerable: false,
    writable: false,
    value: scrubFragmentKeys
  });
})(typeof globalThis !== "undefined" ? globalThis : window);
