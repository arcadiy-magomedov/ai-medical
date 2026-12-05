(function initAiMedStaticFragmentScrubber(globalObj) {
  "use strict";

  let consumed = false;
  let fragmentPayload = null;

  function scrubStaticFragment(rawHash, pathname, search) {
    const cleanHash = typeof rawHash === "string" && rawHash.startsWith("#")
      ? rawHash.slice(1)
      : (rawHash || "");

    let extractedP = null;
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

        if (decodedKey === "p") {
          try {
            extractedP = decodeURIComponent(rawVal);
          } catch {
            extractedP = rawVal;
          }
        } else {
          preservedParts.push(segment);
        }
      }
    }

    const remainingHash = preservedParts.join("&");
    const rewrittenUrl = (pathname || "/") + (search || "") + (remainingHash ? "#" + remainingHash : "");
    return {
      p: extractedP,
      remainingHash: remainingHash,
      rewrittenUrl: rewrittenUrl
    };
  }

  if (globalObj && globalObj.location) {
    const result = scrubStaticFragment(
      globalObj.location.hash,
      globalObj.location.pathname,
      globalObj.location.search
    );
    fragmentPayload = result.p;

    if (globalObj.history && typeof globalObj.history.replaceState === "function") {
      globalObj.history.replaceState(null, "", result.rewrittenUrl);
    } else {
      globalObj.location.hash = result.remainingHash ? "#" + result.remainingHash : "";
    }
  }

  Object.defineProperty(globalObj, "__aimedConsumeFragmentPayload", {
    configurable: false,
    enumerable: false,
    writable: false,
    value: function consumeFragmentPayloadOnce() {
      if (consumed) {
        return null;
      }
      consumed = true;
      const val = fragmentPayload;
      fragmentPayload = null;
      return val;
    }
  });

  Object.defineProperty(globalObj, "__aimedScrubFragmentForTest", {
    configurable: false,
    enumerable: false,
    writable: false,
    value: scrubStaticFragment
  });
})(typeof globalThis !== "undefined" ? globalThis : window);
