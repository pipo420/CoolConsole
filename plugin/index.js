const ppro = require("premierepro");

const SERVER_URL = "ws://localhost:47821";
// Enlace que el instalador registra en Windows para abrir CoolConsole.exe.
const LAUNCH_URL = "coolconsole://abrir";
const RETRY_MS = 2000;

// Los nombres visibles dependen del idioma de Premiere; matchName no.
// `index` es la posición habitual del parámetro, por si el nombre no se reconoce.
const PARAMS = {
  scale: {
    label: "Escala", media: "video", component: /^AE\.ADBE Motion$/i, componentNames: ["motion", "movimiento"],
    names: ["scale", "escala", "scale height", "altura de escala"], index: 1, type: "number", min: 0,
  },
  rotation: {
    label: "Rotación", media: "video", component: /^AE\.ADBE Motion$/i, componentNames: ["motion", "movimiento"],
    names: ["rotation", "rotación", "rotacion"], index: 4, type: "number",
  },
  position: {
    label: "Posición", media: "video", component: /^AE\.ADBE Motion$/i, componentNames: ["motion", "movimiento"],
    names: ["position", "posición", "posicion"], index: 0, type: "point",
  },
  opacity: {
    label: "Opacidad", media: "video", component: /^AE\.ADBE Opacity$/i, componentNames: ["opacity", "opacidad"],
    names: ["opacity", "opacidad"], index: 0, type: "number", min: 0, max: 100,
  },
  volume: {
    label: "Volumen", media: "audio", component: /^Internal Volume/i, componentNames: ["volume", "volumen"],
    names: ["level", "nivel"], index: 1, type: "number",
  },
};

// ---------- Conversión de unidades ----------

// Premiere guarda el volumen como amplitud, donde 1 equivale a +15 dB.
const MAX_DB = 15;
const dbToRaw = (db) => Math.pow(10, (db - MAX_DB) / 20);
const rawToDb = (raw) => 20 * Math.log10(raw) + MAX_DB;

function nextVolume(raw, op, amount) {
  if (raw < 0 || raw > 1) throw new Error(`Volumen: unidad inesperada (${raw})`);
  if (op === "add" && raw === 0) throw new Error("Volumen: el clip está en silencio; usa un valor fijo, como v -6");
  const db = op === "add" ? rawToDb(raw) + amount : amount;
  return dbToRaw(Math.min(db, MAX_DB));
}

function toXY(value) {
  if (Array.isArray(value)) return { x: value[0], y: value[1] };
  if (value && typeof value.x === "number" && typeof value.y === "number") return { x: value.x, y: value.y };
  return null;
}

// La posición puede venir normalizada (0,5 = centro) o en píxeles.
function nextPosition(current, changes, frame) {
  const normalized = Math.abs(current.x) <= 10 && Math.abs(current.y) <= 10;
  const size = normalized ? { x: frame.width, y: frame.height } : { x: 1, y: 1 };
  const next = { x: current.x, y: current.y };
  for (const c of changes) {
    const amount = c.v / size[c.axis];
    next[c.axis] = c.op === "add" ? next[c.axis] + amount : amount;
  }
  return next;
}

function nextNumber(key, current, changes) {
  const spec = PARAMS[key];
  let value = current;
  for (const c of changes) {
    if (key === "volume") {
      value = nextVolume(value, c.op, c.v);
      continue;
    }
    value = c.op === "add" ? value + c.v : c.v;
    if (spec.min !== undefined) value = Math.max(spec.min, value);
    if (spec.max !== undefined) value = Math.min(spec.max, value);
  }
  return value;
}

// ---------- Lectura del proyecto ----------

async function getContext() {
  const project = await ppro.Project.getActiveProject();
  if (!project) throw new Error("No hay ningún proyecto abierto");
  const sequence = await project.getActiveSequence();
  if (!sequence) throw new Error("No hay ninguna secuencia activa");
  const selection = await sequence.getSelection();
  const items = selection ? await selection.getTrackItems() : [];
  const clips = [];
  for (const item of items) {
    if (item instanceof ppro.VideoClipTrackItem) clips.push({ item, media: "video" });
    else if (item instanceof ppro.AudioClipTrackItem) clips.push({ item, media: "audio" });
  }
  if (!clips.length) throw new Error("No hay clips seleccionados");
  return { project, sequence, clips };
}

async function readComponents(project, item) {
  const chain = await item.getComponentChain();
  const components = [];
  project.lockedAccess(() => {
    const count = chain.getComponentCount();
    for (let i = 0; i < count; i++) {
      const component = chain.getComponentAtIndex(i);
      const params = [];
      const paramCount = component.getParamCount();
      for (let p = 0; p < paramCount; p++) params.push(component.getParam(p));
      components.push({ component, params });
    }
  });
  for (const c of components) {
    c.matchName = await c.component.getMatchName();
    c.displayName = await c.component.getDisplayName();
  }
  return components;
}

const lower = (text) => String(text || "").trim().toLowerCase();

function findParam(components, key) {
  const spec = PARAMS[key];
  const owner =
    components.find((c) => spec.component.test(c.matchName || "")) ||
    components.find((c) => spec.componentNames.includes(lower(c.displayName)));
  if (!owner) return null;
  const param = owner.params.find((p) => spec.names.includes(lower(p.displayName))) || owner.params[spec.index];
  return param ? { owner, param } : null;
}

// Los keyframes usan el tiempo interno del clip, no el de la secuencia.
async function getClipTime(item, playhead) {
  const start = await item.getStartTime();
  const end = await item.getEndTime();
  const inPoint = await item.getInPoint();
  return {
    time: playhead.subtract(start).add(inPoint),
    inside: playhead.seconds >= start.seconds && playhead.seconds < end.seconds,
  };
}

// Inicio y último fotograma visible del clip, en su tiempo interno.
async function getClipSpan(item, frameTime) {
  const start = await item.getStartTime();
  const end = await item.getEndTime();
  const first = await item.getInPoint();
  const last = first.add(end.subtract(start)).subtract(frameTime);
  if (last.seconds <= first.seconds) throw new Error("El clip es demasiado corto para animarlo");
  return { first, last };
}

// ---------- Aplicar ----------

function groupChanges(changes) {
  const groups = new Map();
  for (const c of changes) {
    const key = c.p === "x" || c.p === "y" ? "position" : c.p;
    if (!PARAMS[key]) throw new Error(`Parámetro desconocido: ${c.p}`);
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push({ op: c.op, v: typeof c.v === "number" ? c.v : null, to: typeof c.to === "number" ? c.to : null, axis: c.p });
  }
  return groups;
}

function nextValue(key, param, current, changes, frame) {
  const spec = PARAMS[key];
  if (spec.type === "point") {
    const xy = toXY(current);
    if (!xy) throw new Error(`${spec.label}: valor inesperado en "${param.displayName}"`);
    const next = nextPosition(xy, changes, frame);
    return new ppro.PointF(next.x, next.y);
  }
  if (typeof current !== "number") throw new Error(`${spec.label}: valor inesperado en "${param.displayName}"`);
  return nextNumber(key, current, changes);
}

async function planParam(key, changes, components, clip, { playhead, frame, frameTime }) {
  const spec = PARAMS[key];
  const found = findParam(components, key);
  if (!found) throw new Error(`${spec.label}: no encontré ese parámetro en el clip`);

  const { time, inside } = await getClipTime(clip.item, playhead);
  const targets = [found.param];

  // Con "Escala uniforme" desactivada, el ancho es un parámetro aparte.
  if (key === "scale" && found.owner.params[3]) {
    const uniform = await found.owner.params[3].getValueAtTime(time);
    if (uniform && uniform.value === false) targets.push(found.owner.params[2]);
  }

  const range = changes.some((c) => c.to !== null);
  const writes = [];
  for (const param of targets) {
    const animated = param.isTimeVarying();
    if (range || animated) {
      const speed = await clip.item.getSpeed();
      if (Math.abs(speed - 1) > 1e-6) {
        throw new Error(`${spec.label}: no puedo crear keyframes en clips con la velocidad cambiada`);
      }
    }
    let keys;
    if (range) {
      const { first, last } = await getClipSpan(clip.item, frameTime);
      const { value: current } = await param.getValueAtTime(first);
      // En "s to 120" el valor inicial es el que ya tiene el clip.
      const starts = changes.filter((c) => c.v !== null);
      const finals = changes.map((c) => (c.to === null ? c : { ...c, v: c.to }));
      keys = [
        { time: first, value: nextValue(key, param, current, starts, frame) },
        { time: last, value: nextValue(key, param, current, finals, frame) },
      ];
    } else {
      if (animated && !inside) throw new Error(`${spec.label}: está animada y el playhead no está sobre el clip`);
      const { value: current } = await param.getValueAtTime(time);
      keys = [{ time, value: nextValue(key, param, current, changes, frame) }];
    }
    writes.push({ param, keys, animated, range, label: spec.label });
  }
  return writes;
}

const sameTime = (a, b) => Math.abs(a.seconds - b.seconds) < 0.005;

function addKeyframe(compound, param, { time, value }) {
  const keyframe = param.createKeyframe(value);
  keyframe.position = time;
  compound.addAction(param.createAddKeyframeAction(keyframe));
}

// Un rango sustituye la animación anterior: estos son los keyframes que sobran.
function staleKeyframes(write) {
  return write.param.getKeyframeListAsTickTimes().filter((t) => !write.keys.some((k) => sameTime(k.time, t)));
}

function addWrite(compound, write) {
  const { param, keys } = write;
  if (!write.range && !write.animated) {
    compound.addAction(param.createSetValueAction(param.createKeyframe(keys[0].value), true));
    return;
  }
  const stale = write.range && write.animated ? staleKeyframes(write) : [];
  if (!write.animated) compound.addAction(param.createSetTimeVaryingAction(true));
  for (const key of keys) addKeyframe(compound, param, key);
  for (const time of stale) compound.addAction(param.createRemoveKeyframeAction(time, true));
}

// Activar la animación puede dejar un keyframe de más o impedir crear los nuevos
// en el mismo paso. Si ocurre, lo corrige en un segundo paso.
function settleRanges(project, writes) {
  const fixes = [];
  project.lockedAccess(() => {
    for (const write of writes.filter((w) => w.range)) {
      const times = write.param.getKeyframeListAsTickTimes();
      const missing = write.keys.filter((k) => !times.some((t) => sameTime(t, k.time)));
      const stale = staleKeyframes(write);
      if (missing.length || stale.length) fixes.push({ param: write.param, missing, stale });
    }
  });
  if (!fixes.length) return false;
  runTransaction(project, "CoolConsole: ajustar keyframes", (compound) => {
    for (const { param, missing, stale } of fixes) {
      for (const key of missing) addKeyframe(compound, param, key);
      for (const time of stale) compound.addAction(param.createRemoveKeyframeAction(time, true));
    }
  });
  return true;
}

function runTransaction(project, label, build) {
  let ok = false;
  let failure = null;
  project.lockedAccess(() => {
    try {
      ok = project.executeTransaction(build, label);
    } catch (err) {
      failure = err;
    }
  });
  if (failure) throw failure;
  if (!ok) throw new Error("Premiere rechazó el cambio");
}

async function wasWritten(write) {
  const close = (a, b) => Math.abs(a - b) <= 0.001 * Math.max(1, Math.abs(b));
  for (const key of write.keys) {
    const { value } = await write.param.getValueAtTime(key.time);
    if (typeof key.value === "number") {
      if (!close(value, key.value)) return false;
    } else if (typeof key.value === "boolean") {
      if (value !== key.value) return false;
    } else {
      const xy = toXY(value);
      if (!xy || !close(xy.x, key.value.x) || !close(xy.y, key.value.y)) return false;
    }
  }
  return !write.range || write.param.getKeyframeListAsTickTimes().length === write.keys.length;
}

// `changesFor` permite valores distintos por clip (lo usa "fit").
async function applyParams(changes, changesFor = null) {
  const { project, sequence, clips } = await getContext();
  const groups = groupChanges(changes);
  const timing = {
    playhead: await sequence.getPlayerPosition(),
    frame: await sequence.getFrameSize(),
    frameTime: ppro.TickTime.createWithTicks(String(await sequence.getTimebase())),
  };

  const writes = [];
  const problems = [];
  const matched = new Set();
  let touched = 0;

  for (const clip of clips) {
    const keys = [...groups.keys()].filter((key) => PARAMS[key].media === clip.media);
    if (!keys.length) continue;
    keys.forEach((key) => matched.add(key));
    let clipGroups = groups;
    if (changesFor) {
      try {
        clipGroups = groupChanges(await changesFor(clip, timing));
      } catch (err) {
        problems.push(err.message);
        continue;
      }
    }
    const components = await readComponents(project, clip.item);
    let any = false;
    for (const key of keys) {
      try {
        writes.push(...(await planParam(key, clipGroups.get(key), components, clip, timing)));
        any = true;
      } catch (err) {
        problems.push(err.message);
      }
    }
    if (any) touched++;
  }
  for (const key of groups.keys()) {
    if (!matched.has(key)) {
      problems.push(`${PARAMS[key].label}: no hay clips de ${PARAMS[key].media} seleccionados`);
    }
  }
  if (!writes.length) throw new Error([...new Set(problems)].join("\n"));

  runTransaction(project, "CoolConsole: cambiar parámetros", (compound) => {
    for (const write of writes) addWrite(compound, write);
  });
  const settled = settleRanges(project, writes);

  for (const write of writes) {
    if (!(await wasWritten(write))) problems.push(`${write.label}: el valor final no coincide con el pedido`);
  }
  return report(`Cambios aplicados a ${touched} clip(s)${settled ? " (en dos pasos)" : ""}`, problems);
}

// ---------- fit: escala para que el clip quepa en el cuadro ----------

// Tamaño original del video, de los metadatos del proyecto ("1920 x 1080 (1.0)").
async function mediaSize(item) {
  const projectItem = await item.getProjectItem();
  const name = await item.getName();
  let width = 0;
  let height = 0;
  try {
    const xml = await ppro.Metadata.getProjectMetadata(projectItem);
    const info = /VideoInfo[^>]*>\s*([^<]+)/i.exec(xml || "");
    const size = /(\d{2,5})\s*x\s*(\d{2,5})/i.exec(info ? info[1] : xml || "");
    if (size) [width, height] = [Number(size[1]), Number(size[2])];
  } catch (err) {
    // sin metadatos: se avisa abajo
  }
  if (!width || !height) throw new Error(`${name}: no pude leer su tamaño original`);
  let aspect = 1;
  try {
    const clip = ppro.ClipProjectItem.cast(projectItem);
    const interpretation = await clip.getFootageInterpretation();
    const par = interpretation.getPixelAspectRatio();
    if (par > 0) aspect = par;
  } catch (err) {
    // píxeles cuadrados por defecto
  }
  return { width: width * aspect, height };
}

async function fitScale(item, frame) {
  const size = await mediaSize(item);
  return Math.min(frame.width / size.width, frame.height / size.height) * 100;
}

async function applyFit() {
  return applyParams([{ p: "scale", op: "set", v: 100 }], async (clip, timing) => [
    { p: "scale", op: "set", v: await fitScale(clip.item, timing.frame) },
  ]);
}

// ---------- gap: cierra los huecos entre los clips seleccionados ----------

const ticks = (time) => Number(time.ticksNumber !== undefined ? time.ticksNumber : time.ticks);

async function trackClips(sequence, media, index) {
  const track = media === "video" ? await sequence.getVideoTrack(index) : await sequence.getAudioTrack(index);
  if (!track) return [];
  return track.getTrackItems(ppro.Constants.TrackItemType.CLIP, false);
}

async function closeGaps() {
  const { project, sequence, clips } = await getContext();
  const items = [];
  for (const { item, media } of clips) {
    items.push({ item, media, track: await item.getTrackIndex(), start: ticks(await item.getStartTime()), end: ticks(await item.getEndTime()) });
  }

  // Tramos ocupados por la selección (todas las pistas juntas) y huecos entre ellos.
  const spans = [];
  for (const { start, end } of [...items].sort((a, b) => a.start - b.start)) {
    const last = spans[spans.length - 1];
    if (last && start <= last.end) last.end = Math.max(last.end, end);
    else spans.push({ start, end });
  }
  const gapBefore = (time) => {
    let total = 0;
    for (let i = 1; i < spans.length && spans[i].start <= time; i++) total += spans[i].start - spans[i - 1].end;
    return total;
  };
  items.forEach((it) => (it.shift = gapBefore(it.start)));
  const moving = items.filter((it) => it.shift > 0);
  if (!moving.length) throw new Error("No hay huecos entre los clips seleccionados");

  // No se mueve nada si un clip sin seleccionar quedaría en medio.
  const tracks = new Map();
  for (const it of items) {
    const key = `${it.media}:${it.track}`;
    const range = tracks.get(key) || { media: it.media, track: it.track, from: Infinity, to: -Infinity, own: new Set() };
    range.from = Math.min(range.from, it.start);
    range.to = Math.max(range.to, it.end);
    range.own.add(`${it.start}-${it.end}`);
    tracks.set(key, range);
  }
  for (const range of tracks.values()) {
    for (const other of await trackClips(sequence, range.media, range.track)) {
      const start = ticks(await other.getStartTime());
      const end = ticks(await other.getEndTime());
      if (range.own.has(`${start}-${end}`)) continue;
      if (start < range.to && end > range.from) {
        const label = `${range.media === "video" ? "V" : "A"}${range.track + 1}`;
        throw new Error(`Hay un clip sin seleccionar entre los seleccionados (pista ${label}); selecciónalo también o muévelo`);
      }
    }
  }

  const moveAll = (list, label) =>
    runTransaction(project, label, (compound) => {
      for (const it of [...list].sort((a, b) => a.start - b.start)) {
        compound.addAction(it.item.createMoveAction(ppro.TickTime.createWithTicks(String(-it.shift))));
      }
    });
  const offTarget = async (list) => {
    const wrong = [];
    for (const it of list) {
      const now = ticks(await it.item.getStartTime());
      if (now !== it.start - it.shift) wrong.push({ ...it, shift: now - (it.start - it.shift), start: now });
    }
    return wrong;
  };

  // Mover un clip puede mover también su audio o video enlazado. Se mueve primero un tipo
  // y luego solo lo que no se haya movido ya.
  const firstMedia = moving.some((it) => it.media === "video") ? "video" : "audio";
  moveAll(moving.filter((it) => it.media === firstMedia), "CoolConsole: cerrar huecos");
  const rest = (await offTarget(moving.filter((it) => it.media !== firstMedia))).map((it) => ({ ...it, shift: it.shift }));
  if (rest.length) moveAll(rest, "CoolConsole: cerrar huecos (enlazados)");

  const problems = (await offTarget(moving)).length ? ["Algunos clips no quedaron en su sitio; revisa la línea de tiempo"] : [];
  return report(`Huecos cerrados: ${moving.length} clip(s) movidos${rest.length ? " (en dos pasos)" : ""}`, problems);
}

// ---------- Efectos ----------

async function createEffect(effect, item) {
  const component =
    effect.kind === "video"
      ? await ppro.VideoFilterFactory.createComponent(effect.id)
      : await ppro.AudioFilterFactory.createComponentByDisplayName(effect.id, item);
  if (!component) throw new Error(`Premiere no pudo crear "${effect.name}"`);
  return component;
}

function paramsOf(project, component) {
  const params = [];
  project.lockedAccess(() => {
    const count = component.getParamCount();
    for (let i = 0; i < count; i++) params.push(component.getParam(i));
  });
  return params;
}

// getStartValue devuelve un Keyframe ({ value: { value } }) o el valor directamente.
function plainValue(start) {
  let value = start;
  while (value && typeof value === "object" && "value" in value) value = value.value;
  return value;
}

// Premiere solo da los parámetros de un efecto cuando ya está en un clip.
// Por eso Tab lo aplica en ese momento; Enter lo deja con los valores elegidos y Esc lo quita.
let preview = null; // { effect, instances: [{ item, index, span }] }

async function effectTargets(effect) {
  const context = await getContext();
  const targets = context.clips.filter((clip) => clip.media === effect.kind);
  if (!targets.length) throw new Error(`"${effect.name}" necesita un clip de ${effect.kind} seleccionado`);
  return { ...context, targets };
}

// Añade el efecto al final de cada clip y devuelve dónde quedó.
async function appendEffect(project, effect, targets) {
  const additions = [];
  for (const { item } of targets) {
    const chain = await item.getComponentChain();
    additions.push({ item, chain, component: await createEffect(effect, item), index: await countComponents(project, item) });
  }
  runTransaction(project, `CoolConsole: ${effect.name}`, (compound) => {
    for (const a of additions) compound.addAction(a.chain.createAppendComponentAction(a.component));
  });
  return additions.map(({ item, index }) => ({ item, index }));
}

async function componentAt(project, item, index) {
  const chain = await item.getComponentChain();
  let component = null;
  project.lockedAccess(() => {
    if (index < chain.getComponentCount()) component = chain.getComponentAtIndex(index);
  });
  return { chain, component };
}

async function describeParams(params) {
  const described = [];
  for (let index = 0; index < params.length; index++) {
    const name = String(params[index].displayName || "").trim();
    if (!name) continue;
    let value = null;
    let kind = "other";
    try {
      const raw = plainValue(await params[index].getStartValue());
      if (typeof raw === "number") [kind, value] = ["number", raw];
      else if (typeof raw === "boolean") [kind, value] = ["bool", raw ? 1 : 0];
    } catch (err) {
      // Sin valor legible: se muestra, pero no se puede editar.
    }
    described.push({ index, name, value, kind });
  }
  return described;
}

async function removeInstances(project, instances, label) {
  const removals = [];
  for (const { item, index } of instances) {
    const { chain, component } = await componentAt(project, item, index);
    if (component) removals.push({ chain, component });
  }
  if (!removals.length) return;
  runTransaction(project, label, (compound) => {
    for (const { chain, component } of removals) compound.addAction(chain.createRemoveComponentAction(component));
  });
}

// Tab: aplica el efecto con sus valores por defecto y devuelve sus parámetros.
async function describeEffect(effect) {
  preview = null;
  const { project, targets } = await effectTargets(effect);
  const instances = await appendEffect(project, effect, targets);
  try {
    const { component } = await componentAt(project, instances[0].item, instances[0].index);
    if (!component) throw new Error("No encontré el efecto en el clip");
    const params = await describeParams(paramsOf(project, component));
    preview = { effect, instances };
    return params;
  } catch (err) {
    await removeInstances(project, instances, `CoolConsole: quitar ${effect.name}`);
    throw err;
  }
}

async function cancelPreview() {
  if (!preview) return report("Nada que cancelar", []);
  const { effect, instances } = preview;
  preview = null;
  const project = await ppro.Project.getActiveProject();
  await removeInstances(project, instances, `CoolConsole: quitar ${effect.name}`);
  return report(`${effect.name} quitado`, []);
}

// Valores elegidos en la barra, como escrituras sobre los parámetros del efecto.
function effectWrites(params, values, span) {
  return values.map((v) => {
    const param = params[v.index];
    if (!param) throw new Error(`El efecto no tiene el parámetro ${v.index}`);
    const convert = (n) => (v.kind === "bool" ? n !== 0 : n);
    const range = typeof v.to === "number";
    const keys = range
      ? [{ time: span.first, value: convert(v.v) }, { time: span.last, value: convert(v.to) }]
      : [{ time: span.first, value: convert(v.v) }];
    return { param, keys, range, animated: param.isTimeVarying(), label: String(param.displayName || `Parámetro ${v.index}`).trim() };
  });
}

async function countComponents(project, item) {
  const chain = await item.getComponentChain();
  let count = 0;
  project.lockedAccess(() => (count = chain.getComponentCount()));
  return count;
}

async function checkAnimatable(item) {
  if (Math.abs((await item.getSpeed()) - 1) > 1e-6) {
    throw new Error("No puedo crear keyframes en clips con la velocidad cambiada");
  }
}

// Enter: deja el efecto (el de la vista previa, o uno nuevo) con los valores elegidos.
async function applyEffect(effect, values = [], fromPreview = false) {
  const usePreview = fromPreview && preview && preview.effect.id === effect.id && preview.effect.kind === effect.kind;
  const animates = values.some((v) => typeof v.to === "number");
  let instances;
  let project;
  let sequence;
  if (usePreview) {
    instances = preview.instances;
    project = await ppro.Project.getActiveProject();
    sequence = await project.getActiveSequence();
  } else {
    const context = await effectTargets(effect);
    ({ project, sequence } = context);
    if (animates) for (const { item } of context.targets) await checkAnimatable(item);
    instances = await appendEffect(project, effect, context.targets);
  }
  preview = null;
  const frameTime = animates ? ppro.TickTime.createWithTicks(String(await sequence.getTimebase())) : null;
  if (!values.length) return report(`${effect.name} aplicado a ${instances.length} clip(s)`, []);

  const writes = [];
  const problems = [];
  for (const { item, index } of instances) {
    const { component } = await componentAt(project, item, index);
    if (!component) {
      problems.push("No encontré el efecto en uno de los clips");
      continue;
    }
    try {
      if (animates) await checkAnimatable(item);
      const span = animates ? await getClipSpan(item, frameTime) : { first: await item.getInPoint() };
      writes.push(...effectWrites(paramsOf(project, component), values, span));
    } catch (err) {
      problems.push(err.message);
    }
  }
  if (writes.length) {
    runTransaction(project, `CoolConsole: valores de ${effect.name}`, (compound) => writes.forEach((w) => addWrite(compound, w)));
    settleRanges(project, writes);
    for (const w of writes) {
      if (!(await wasWritten(w))) problems.push(`${w.label}: Premiere no aceptó el valor`);
    }
  }
  return report(`${effect.name} aplicado a ${instances.length} clip(s)`, problems);
}

function report(done, problems) {
  const unique = [...new Set(problems)];
  return { ok: unique.length === 0, message: [done, ...unique].join("\n") };
}

// ---------- Lista de efectos y diagnóstico ----------

async function listEffects() {
  const ids = await ppro.VideoFilterFactory.getMatchNames();
  const names = await ppro.VideoFilterFactory.getDisplayNames();
  const paired = ids.length === names.length;
  const video = ids.map((id, i) => ({ kind: "video", id, name: (paired && names[i]) || id }));
  const audio = (await ppro.AudioFilterFactory.getDisplayNames()).map((name) => ({ kind: "audio", id: name, name }));
  return { effects: [...video, ...audio], paired };
}

// Solo lee: no modifica el proyecto.
async function diagnose() {
  const lines = [];
  const { effects, paired } = await listEffects();
  lines.push(`Efectos: ${effects.length} (nombres e identificadores emparejados: ${paired})`);
  for (const e of effects) lines.push(`  [${e.kind}] ${e.name}  <${e.id}>`);

  const { project, sequence, clips } = await getContext();
  const playhead = await sequence.getPlayerPosition();
  const frame = await sequence.getFrameSize();
  lines.push(`Secuencia: ${frame.width}x${frame.height}, playhead ${playhead.seconds}s`);
  for (const { item, media } of clips) {
    const { time, inside } = await getClipTime(item, playhead);
    const inPoint = await item.getInPoint();
    const speed = await item.getSpeed();
    lines.push(`Clip de ${media}: entrada ${inPoint.seconds}s, tiempo interno ${time.seconds}s, playhead encima: ${inside}, velocidad ${speed}`);
    for (const c of await readComponents(project, item)) {
      lines.push(`  ${c.displayName} <${c.matchName}>`);
      for (let i = 0; i < c.params.length; i++) {
        const param = c.params[i];
        let detail;
        try {
          const { value } = await param.getValueAtTime(time);
          detail = JSON.stringify(value);
          if (param.isTimeVarying()) {
            detail += " keyframes en " + param.getKeyframeListAsTickTimes().map((t) => t.seconds).join(", ");
          }
        } catch (err) {
          detail = `(no se pudo leer: ${err.message || err})`;
        }
        lines.push(`    ${i}. ${param.displayName} = ${detail}`);
      }
    }
  }
  return lines.join("\n");
}

// ---------- Conexión con la app ----------

let socket = null;

const setText = (id, text) => {
  const node = document.getElementById(id);
  if (node) node.textContent = text;
};

function send(message) {
  if (socket && socket.readyState === 1) socket.send(JSON.stringify(message));
}

async function handleMessage(data) {
  const request = JSON.parse(data);
  if (request.type === "describe") {
    try {
      send({ type: "params", id: request.id, ok: true, params: await describeEffect(request.effect) });
    } catch (err) {
      send({ type: "params", id: request.id, ok: false, message: String((err && err.message) || err) });
    }
    return;
  }
  let result;
  try {
    if (request.type === "params") result = await applyParams(request.changes);
    else if (request.type === "effect") result = await applyEffect(request.effect, request.values || [], !!request.fromPreview);
    else if (request.type === "cancel") result = await cancelPreview();
    else if (request.type === "command" && request.name === "fit") result = await applyFit();
    else if (request.type === "command" && request.name === "gap") result = await closeGaps();
    else if (request.type === "diagnose") {
      send({ type: "diagnosis", text: await diagnose() });
      result = { ok: true, message: "Diagnóstico guardado" };
    } else result = { ok: false, message: `Orden desconocida: ${request.type}` };
  } catch (err) {
    result = { ok: false, message: String((err && err.message) || err) };
  }
  setText("log", result.message);
  send({ type: "result", id: request.id, ok: result.ok, message: result.message });
}

function connect() {
  let retried = false;
  const retry = (detail) => {
    if (retried) return;
    retried = true;
    socket = null;
    setText("status", `Sin conexión con la app${detail ? ` (${detail})` : ""}`);
    showLaunch(true);
    setTimeout(connect, RETRY_MS);
  };
  try {
    socket = new WebSocket(SERVER_URL);
  } catch (err) {
    retry(err.message || String(err));
    return;
  }
  socket.onopen = async () => {
    setText("status", "Conectado");
    showLaunch(false);
    try {
      const { effects } = await listEffects();
      send({ type: "effects", effects });
      setText("status", `Conectado · ${effects.length} efectos`);
    } catch (err) {
      setText("log", `No pude leer los efectos: ${err.message || err}`);
    }
  };
  // Una orden cada vez: "s += 10" debe leer el resultado de la anterior.
  let queue = Promise.resolve();
  socket.onmessage = (event) => {
    queue = queue.then(() => handleMessage(event.data)).catch((err) => setText("log", String(err)));
  };
  socket.onerror = () => retry("error de red");
  socket.onclose = () => retry();
}

function showLaunch(visible) {
  const button = document.getElementById("launch");
  if (button) button.style.display = visible ? "block" : "none";
}

async function launchApp() {
  try {
    // Devuelve un texto vacío si Windows abrió el enlace, o el motivo si no.
    const error = await require("uxp").shell.openExternal(LAUNCH_URL, "Abrir la barra de búsqueda CoolConsole");
    setText("log", error ? `No se pudo abrir CoolConsole: ${error}` : "Abriendo CoolConsole…");
  } catch (err) {
    setText("log", `No se pudo abrir CoolConsole: ${err.message || err}. ¿Está instalada con instalar.bat?`);
  }
}

function start() {
  document.getElementById("launch").addEventListener("click", launchApp);
  document.getElementById("diag").addEventListener("click", async () => {
    try {
      const text = await diagnose();
      send({ type: "diagnosis", text });
      setText("log", text);
    } catch (err) {
      setText("log", String(err.message || err));
    }
  });
  connect();
}

if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start);
else start();
