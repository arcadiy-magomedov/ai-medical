const COPY = {
  en: {
    reopenPrompt: "Tap the button on the Telegram keyboard below to open your session — local drafts are saved.",
    payloadTooLarge: "Submission exceeds Telegram's 4 KB limit. Shorten optional notes and try again.",
    unanswered: "Unanswered",
    submitted: "Sent to Telegram! Returning to chat...",
    discardBtn: "Discard Draft"
  },
  ru: {
    reopenPrompt: "Нажмите кнопку клавиатуры Telegram ниже, чтобы открыть карточку — черновик сохранён.",
    payloadTooLarge: "Размер ответа превышает лимит 4 КБ. Сократите заметку и повторите.",
    unanswered: "Без ответа",
    submitted: "Отправлено в Telegram! Возвращаемся в чат...",
    discardBtn: "Отклонить черновик"
  },
  cs: {
    reopenPrompt: "Klepněte na tlačítko klávesnice v Telegramu pro otevření relace — návrh je uložen.",
    payloadTooLarge: "Odpověď překračuje limit 4 KB. Zkraťte prosím poznámku.",
    unanswered: "Nezodpovězeno",
    submitted: "Odesláno do Telegramu! Návrat do chatu...",
    discardBtn: "Zahodit návrh"
  }
};

const runtime = {
  locale: "en",
  sid: null,
  nonce: null,
  envelope: null,
  draft: {}
};

function t(key) {
  const dict = COPY[runtime.locale] || COPY.en;
  return dict[key] || COPY.en[key] || key;
}

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) {
    node.className = className;
  }
  if (typeof text === "string") {
    node.textContent = text;
  }
  return node;
}

function setStatusMessage(text) {
  const root = document.getElementById("app-root");
  if (!root) {
    return;
  }
  root.replaceChildren();
  const card = el("section", "status-card");
  card.appendChild(el("p", "status-text", text));
  root.appendChild(card);
}

function base64UrlToBytes(b64url) {
  const normalized = String(b64url).replace(/-/g, "+").replace(/_/g, "/");
  const padLen = (4 - (normalized.length % 4)) % 4;
  const binary = atob(normalized + "=".repeat(padLen));
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) {
    out[i] = binary.charCodeAt(i);
  }
  return out;
}

async function decodeStaticFragmentPayload(encodedP) {
  const rawBytes = base64UrlToBytes(encodedP);
  if (typeof DecompressionStream === "function") {
    try {
      const ds = new DecompressionStream("deflate-raw");
      const writer = ds.writable.getWriter();
      writer.write(rawBytes);
      writer.close();
      const jsonText = await new Response(ds.readable).text();
      return JSON.parse(jsonText);
    } catch {
      // Fall back to direct UTF-8 JSON if uncompressed in test harnesses.
    }
  }
  const fallbackText = new TextDecoder().decode(rawBytes);
  return JSON.parse(fallbackText);
}

async function loadSessionDraft(sid) {
  const tg = window.Telegram && window.Telegram.WebApp;
  if (!tg || !tg.DeviceStorage || !sid) {
    return {};
  }
  const raw = await tg.DeviceStorage.getItem(`draft:${sid}`);
  if (!raw) {
    return {};
  }
  try {
    return JSON.parse(raw) || {};
  } catch {
    return {};
  }
}

async function persistSessionDraft() {
  const tg = window.Telegram && window.Telegram.WebApp;
  if (!tg || !tg.DeviceStorage || !runtime.sid) {
    return;
  }
  await tg.DeviceStorage.setItem(`draft:${runtime.sid}`, JSON.stringify(runtime.draft));
}

async function sendWebAppSubmission(kind, payload, clearDraftOnComplete) {
  const tg = window.Telegram && window.Telegram.WebApp;
  if (!tg || typeof tg.sendData !== "function" || !runtime.sid || !runtime.nonce) {
    return;
  }
  const wireJson = JSON.stringify({
    v: 1,
    sid: runtime.sid,
    nonce: runtime.nonce,
    kind,
    payload
  });
  const utf8Bytes = new TextEncoder().encode(wireJson);
  if (utf8Bytes.byteLength > 4096) {
    setStatusMessage(t("payloadTooLarge"));
    return;
  }
  if (clearDraftOnComplete && tg.DeviceStorage) {
    await tg.DeviceStorage.removeItem(`draft:${runtime.sid}`);
  }
  setStatusMessage(t("submitted"));
  tg.sendData(wireJson);
}

function renderHeaderBadge(badge) {
  runtime.locale = badge.locale || "en";
  const header = document.getElementById("patient-header");
  const personaNode = document.getElementById("persona-title");
  const modeNode = document.getElementById("clinical-mode-pill");
  const idNode = document.getElementById("patient-identity");
  if (!header || !personaNode || !modeNode || !idNode) {
    return;
  }
  personaNode.textContent = badge.personaTitle;
  modeNode.textContent = badge.clinicalMode === "pediatric" ? "Pediatric (<18y)" : "Adult";
  idNode.textContent = `${badge.patientDisplayName} (${badge.exactAgeLabel})`;
  header.hidden = false;
}

function renderCollectIntakeSurface(root, spec) {
  const card = el("section", "card");
  card.appendChild(el("h1", "surface-title", spec.titleLocalized));
  const savedAnswers = runtime.draft.answers || {};
  const answerState = new Map(Object.entries(savedAnswers));
  const selectedZones = new Set(Array.isArray(runtime.draft.zones) ? runtime.draft.zones : []);

  const syncFormDraft = () => {
    runtime.draft.answers = Object.fromEntries(answerState.entries());
    runtime.draft.zones = Array.from(selectedZones);
    persistSessionDraft();
  };

  if (spec.formGroup && Array.isArray(spec.formGroup.fields)) {
    for (const field of spec.formGroup.fields) {
      card.appendChild(buildIntakeFieldElement(field, answerState, syncFormDraft));
    }
  }

  if (spec.bodyMapSelector) {
    card.appendChild(buildBodyMapElement(spec.bodyMapSelector, selectedZones, syncFormDraft));
  }

  const submitBtn = el("button", "btn btn-primary", spec.submitButtonLabelLocalized);
  submitBtn.type = "button";
  submitBtn.addEventListener("click", async () => {
    submitBtn.disabled = true;
    const answers = [];
    if (spec.formGroup && Array.isArray(spec.formGroup.fields)) {
      for (const f of spec.formGroup.fields) {
        answers.push(serializeFieldAnswer(f, answerState.get(f.fieldId)));
      }
    }
    await sendWebAppSubmission("form_submitted", {
      answers,
      selectedBodyZones: Array.from(selectedZones)
    }, true);
  });

  card.appendChild(submitBtn);
  root.appendChild(card);
}

function buildIntakeFieldElement(field, answerState, onDraftChange) {
  const wrap = el("div", "field-block");
  wrap.appendChild(el("label", "field-label", field.labelLocalized));
  const priorVal = answerState.get(field.fieldId);

  if (field.kind === "short_text" || field.kind === "long_text") {
    const inp = el(field.kind === "long_text" ? "textarea" : "input", "text-input");
    inp.maxLength = field.maxLength || (field.kind === "long_text" ? 800 : 200);
    if (typeof priorVal === "string") {
      inp.value = priorVal;
    }
    inp.addEventListener("input", () => {
      answerState.set(field.fieldId, inp.value);
      onDraftChange();
    });
    wrap.appendChild(inp);
  } else if (field.kind === "decimal_quantity") {
    const inp = el("input", "number-input");
    inp.type = "text";
    inp.inputMode = "decimal";
    inp.placeholder = field.canonicalUcumUnit || "";
    if (typeof priorVal === "string") {
      inp.value = priorVal;
    }
    inp.addEventListener("input", () => {
      answerState.set(field.fieldId, inp.value.trim());
      onDraftChange();
    });
    wrap.appendChild(inp);
  } else if (field.kind === "local_date") {
    const inp = el("input", "date-input");
    inp.type = "date";
    if (field.minDateIso) {
      inp.min = field.minDateIso;
    }
    if (field.maxDateIso) {
      inp.max = field.maxDateIso;
    }
    if (typeof priorVal === "string") {
      inp.value = priorVal;
    }
    inp.addEventListener("change", () => {
      answerState.set(field.fieldId, inp.value);
      onDraftChange();
    });
    wrap.appendChild(inp);
  } else if (field.kind === "scale_0_10") {
    if (!answerState.has(field.fieldId)) {
      answerState.set(field.fieldId, null);
    }
    const row = el("div", "scale-row");
    const slider = el("input", "");
    slider.type = "range";
    slider.min = "0";
    slider.max = "10";
    slider.step = "1";
    const hasNum = typeof priorVal === "number";
    if (hasNum) {
      slider.value = String(priorVal);
    }
    const badge = el("span", "scale-badge", hasNum ? `${priorVal} / 10` : t("unanswered"));
    slider.addEventListener("input", () => {
      const v = Number.parseInt(slider.value, 10);
      answerState.set(field.fieldId, v);
      badge.textContent = `${v} / 10`;
      onDraftChange();
    });
    row.append(slider, badge);
    wrap.appendChild(row);
  } else if (field.kind === "tri_state_boolean") {
    const initialTri = typeof priorVal === "string" ? priorVal : "unanswered";
    answerState.set(field.fieldId, initialTri);
    const chips = el("div", "chip-row");
    const choices = [
      ["yes", field.yesLabelLocalized || "Yes"],
      ["no", field.noLabelLocalized || "No"],
      ["unsure", field.unsureLabelLocalized || "Not sure"]
    ];
    const buttons = [];
    for (const [token, label] of choices) {
      const btn = el("button", "chip-btn", label);
      btn.type = "button";
      btn.classList.toggle("selected", token === initialTri);
      btn.addEventListener("click", () => {
        const current = answerState.get(field.fieldId);
        const next = current === token ? "unanswered" : token;
        answerState.set(field.fieldId, next);
        for (const b of buttons) {
          b.node.classList.toggle("selected", b.token === next);
        }
        onDraftChange();
      });
      buttons.push({ token, node: btn });
      chips.appendChild(btn);
    }
    wrap.appendChild(chips);
  } else if (field.kind === "single_select" || field.kind === "multi_select") {
    const isMulti = field.kind === "multi_select";
    const selectedSet = new Set(isMulti && Array.isArray(priorVal) ? priorVal : []);
    const chips = el("div", "chip-row");
    for (const opt of field.options || []) {
      const btn = el("button", "chip-btn", opt.labelLocalized);
      btn.type = "button";
      if (isMulti ? selectedSet.has(opt.optionId) : priorVal === opt.optionId) {
        btn.classList.add("selected");
      }
      btn.addEventListener("click", () => {
        if (isMulti) {
          if (selectedSet.has(opt.optionId)) {
            selectedSet.delete(opt.optionId);
          } else if (selectedSet.size < 12) {
            selectedSet.add(opt.optionId);
          }
          btn.classList.toggle("selected", selectedSet.has(opt.optionId));
          answerState.set(field.fieldId, Array.from(selectedSet));
        } else {
          answerState.set(field.fieldId, opt.optionId);
          for (const sibling of chips.children) {
            sibling.classList.remove("selected");
          }
          btn.classList.add("selected");
        }
        onDraftChange();
      });
      chips.appendChild(btn);
    }
    wrap.appendChild(chips);
  }

  return wrap;
}

function serializeFieldAnswer(field, val) {
  const base = { fieldId: field.fieldId };
  if (field.kind === "short_text" || field.kind === "long_text") {
    base.textValue = typeof val === "string" ? val : "";
  } else if (field.kind === "decimal_quantity") {
    base.decimalValueText = typeof val === "string" && val.length > 0 ? val : null;
  } else if (field.kind === "local_date") {
    base.localDateIso = typeof val === "string" && val.length > 0 ? val : null;
  } else if (field.kind === "scale_0_10") {
    base.scaleValue = typeof val === "number" ? val : null;
  } else if (field.kind === "tri_state_boolean") {
    base.triStateValue = typeof val === "string" ? val : "unanswered";
  } else if (field.kind === "single_select") {
    base.selectedOptionId = typeof val === "string" ? val : null;
  } else if (field.kind === "multi_select") {
    base.selectedOptionIds = Array.isArray(val) ? val : [];
  }
  return base;
}

function buildBodyMapElement(bodyMapSpec, selectedZones, onDraftChange) {
  const wrap = el("div", "field-block body-map-layout");
  wrap.appendChild(el("label", "field-label", bodyMapSpec.titleLocalized));
  const img = el("img", "silhouette-img");
  img.alt = bodyMapSpec.titleLocalized;
  img.src = bodyMapSpec.silhouette === "pediatric" ? "/svg/anatomy/pediatric.svg" : "/svg/anatomy/adult.svg";
  wrap.appendChild(img);

  const chips = el("div", "chip-row");
  for (const zone of bodyMapSpec.allowedZones || []) {
    const btn = el("button", "chip-btn", zone.replace(/_/g, " "));
    btn.type = "button";
    btn.classList.toggle("selected", selectedZones.has(zone));
    btn.addEventListener("click", () => {
      if (selectedZones.has(zone)) {
        selectedZones.delete(zone);
      } else if (selectedZones.size < (bodyMapSpec.maxSelections || 12)) {
        selectedZones.add(zone);
      }
      btn.classList.toggle("selected", selectedZones.has(zone));
      onDraftChange();
    });
    chips.appendChild(btn);
  }
  wrap.appendChild(chips);
  return wrap;
}

function renderEditableTable(root, spec) {
  const block = spec.editableTable;
  const card = el("section", "card");
  card.appendChild(el("h1", "surface-title", block.titleLocalized));
  const rowStates = Array.isArray(runtime.draft.tableRows)
    ? runtime.draft.tableRows.map((r) => ({ ...r }))
    : block.rows.map((r) => ({ ...r }));

  const syncTableDraft = () => {
    runtime.draft.tableRows = rowStates;
    persistSessionDraft();
  };

  for (const r of rowStates) {
    const grid = el("div", "table-grid-row");
    const inc = el("input", "");
    inc.type = "checkbox";
    inc.checked = Boolean(r.included);
    inc.addEventListener("change", () => {
      r.included = inc.checked;
      syncTableDraft();
    });

    const nameInp = el("input", "text-input");
    nameInp.value = r.nameText || "";
    nameInp.addEventListener("input", () => {
      r.nameText = nameInp.value;
      syncTableDraft();
    });

    const valInp = el("input", "text-input");
    valInp.value = r.valueText || "";
    valInp.addEventListener("input", () => {
      r.valueText = valInp.value;
      syncTableDraft();
    });

    const unitInp = el("input", "text-input");
    unitInp.value = r.unitText || "";
    unitInp.addEventListener("input", () => {
      r.unitText = unitInp.value;
      syncTableDraft();
    });

    const rangeInp = el("input", "text-input");
    rangeInp.value = r.refRangeText || "";
    rangeInp.addEventListener("input", () => {
      r.refRangeText = rangeInp.value;
      syncTableDraft();
    });

    grid.append(inc, nameInp, valInp, unitInp, rangeInp);
    card.appendChild(grid);
  }

  const confirmBtn = el("button", "btn btn-primary", spec.submitButtonLabelLocalized);
  confirmBtn.type = "button";
  confirmBtn.addEventListener("click", async () => {
    confirmBtn.disabled = true;
    await sendWebAppSubmission("editable_table_confirmed", {
      expectedRevision: block.expectedRevision,
      rows: rowStates
    }, true);
  });

  const discardBtn = el("button", "btn btn-outline", t("discardBtn"));
  discardBtn.type = "button";
  discardBtn.addEventListener("click", async () => {
    discardBtn.disabled = true;
    await sendWebAppSubmission("editable_table_discarded", {}, true);
  });

  card.append(confirmBtn, discardBtn);
  root.appendChild(card);
}

function renderTimeSeriesChart(root, spec) {
  const chart = spec.timeSeriesChart;
  const card = el("section", "card");
  card.appendChild(el("h1", "surface-title", chart.titleLocalized));
  card.appendChild(el("p", "coaching-cue", chart.subtitleLocalized));
  const canvas = el("canvas", "chart-canvas");
  canvas.width = 640;
  canvas.height = 280;
  card.appendChild(canvas);
  const tooltip = el("p", "coaching-cue", "");
  card.appendChild(tooltip);
  root.appendChild(card);

  const ctx = canvas.getContext("2d");
  const pts = (chart.points || []).map((p) => ({
    raw: p,
    num: Number.parseFloat(p.valueDecimalText)
  })).filter((p) => Number.isFinite(p.num));

  if (!ctx || pts.length === 0) {
    return;
  }

  const minV = Math.min(...pts.map((p) => p.num));
  const maxV = Math.max(...pts.map((p) => p.num));
  const span = maxV - minV || 1;
  const pad = 28;
  const w = canvas.width - pad * 2;
  const h = canvas.height - pad * 2;

  ctx.strokeStyle = "#1b65d4";
  ctx.lineWidth = 2.5;
  ctx.beginPath();
  pts.forEach((pt, idx) => {
    const x = pad + (pts.length === 1 ? w / 2 : (idx / (pts.length - 1)) * w);
    const y = pad + h - ((pt.num - minV) / span) * h;
    pt.px = x;
    pt.py = y;
    if (idx === 0) {
      ctx.moveTo(x, y);
    } else {
      ctx.lineTo(x, y);
    }
  });
  ctx.stroke();

  canvas.addEventListener("pointerdown", (ev) => {
    const rect = canvas.getBoundingClientRect();
    const relX = ((ev.clientX - rect.left) / rect.width) * canvas.width;
    let nearest = pts[0];
    for (const candidate of pts) {
      if (Math.abs(candidate.px - relX) < Math.abs(nearest.px - relX)) {
        nearest = candidate;
      }
    }
    tooltip.textContent = `${nearest.raw.timestampIso.slice(0, 10)}: ${nearest.raw.valueDecimalText} ${chart.unitLabel}`;
  });
}

function renderChecklist(root, spec, currentStateObj) {
  const block = spec.checklistTracker;
  const card = el("section", "card");
  card.appendChild(el("h1", "surface-title", block.titleLocalized));
  const completedSet = new Set(
    Array.isArray(runtime.draft.completedItemIds)
      ? runtime.draft.completedItemIds
      : ((currentStateObj && currentStateObj.completedItemIds) || [])
  );

  for (const item of block.items || []) {
    const row = el("label", "field-block");
    const cb = el("input", "");
    cb.type = "checkbox";
    cb.checked = completedSet.has(item.itemId) || Boolean(item.completed);
    if (cb.checked) {
      completedSet.add(item.itemId);
    }
    cb.addEventListener("change", () => {
      if (cb.checked) {
        completedSet.add(item.itemId);
      } else {
        completedSet.delete(item.itemId);
      }
      runtime.draft.completedItemIds = Array.from(completedSet);
      persistSessionDraft();
    });
    row.append(cb, el("span", "", ` ${item.labelLocalized}`));
    card.appendChild(row);
  }

  const saveBtn = el("button", "btn btn-primary", spec.submitButtonLabelLocalized);
  saveBtn.type = "button";
  saveBtn.addEventListener("click", async () => {
    saveBtn.disabled = true;
    await sendWebAppSubmission("checklist_completed", {
      completedItemIds: Array.from(completedSet)
    }, true);
  });
  card.appendChild(saveBtn);
  root.appendChild(card);
}

function renderEnvelope(envelope) {
  renderHeaderBadge(envelope.headerBadge);
  const root = document.getElementById("app-root");
  if (!root) {
    return;
  }
  root.replaceChildren();

  let stateObj = {};
  try {
    stateObj = JSON.parse(envelope.currentStateJson || "{}");
  } catch {
    stateObj = {};
  }

  const spec = envelope.surfaceSpec;
  if (spec.primaryKind === "intake_form") {
    renderCollectIntakeSurface(root, spec);
  } else if (spec.primaryKind === "editable_table" && spec.editableTable) {
    renderEditableTable(root, spec);
  } else if (spec.primaryKind === "time_series_chart" && spec.timeSeriesChart) {
    renderTimeSeriesChart(root, spec);
  } else if (spec.primaryKind === "checklist_tracker" && spec.checklistTracker) {
    renderChecklist(root, spec, stateObj);
  }
}

async function bootstrapStaticFragmentSession() {
  const tg = window.Telegram && window.Telegram.WebApp;
  if (tg) {
    tg.ready();
    tg.expand();
  }

  const consumeFn = window.__aimedConsumeFragmentPayload;
  const encodedP = typeof consumeFn === "function" ? consumeFn() : null;
  if (!encodedP) {
    setStatusMessage(t("reopenPrompt"));
    return;
  }

  const unpacked = await decodeStaticFragmentPayload(encodedP);
  if (!unpacked || unpacked.v !== 1 || !unpacked.sid || !unpacked.nonce || !unpacked.env) {
    setStatusMessage(t("reopenPrompt"));
    return;
  }

  runtime.sid = unpacked.sid;
  runtime.nonce = unpacked.nonce;
  runtime.envelope = unpacked.env;
  runtime.draft = await loadSessionDraft(unpacked.sid);
  renderEnvelope(unpacked.env);
}

if (typeof document !== "undefined" && document.getElementById("app-root")) {
  bootstrapStaticFragmentSession().catch(() => {
    setStatusMessage(t("reopenPrompt"));
  });
}
