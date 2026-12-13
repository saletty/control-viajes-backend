export const PHOTO_EVIDENCE_DETAILS = Object.freeze({
  ADUANA_ENTRY: {
    type: "FRONTERA",
    label: "Ingreso a Aduana",
    instruction: "Registra una fotografía del camión al ingresar a Aduana, antes de continuar con las fotografías de Parqueo AGESA."
  },
  AGESA_FRONT: {
    type: "SALIDA",
    label: "Frente del camión desde lejos",
    instruction: "Ubícate frente al camión y toma una fotografía desde una distancia que permita verlo completo."
  },
  AGESA_REAR: {
    type: "SALIDA",
    label: "Parte trasera del camión desde lejos",
    instruction: "Toma una fotografía de la parte trasera del camión desde una distancia que permita verlo completo."
  },
  AGESA_SIDE: {
    type: "SALIDA",
    label: "Costado del camión",
    instruction: "Toma una fotografía lateral donde se vea el costado del camión."
  },
  AGESA_SEAL: {
    type: "SALIDA",
    label: "Precintos de cerca",
    instruction: "Acércate a los precintos y toma una fotografía donde se vean claramente."
  },
  NOVELIS_FRONT: {
    type: "LLEGADA",
    label: "Frente del camión desde lejos",
    instruction: "Toma una fotografía del frente del camión desde lejos en la ubicación NOVELIS."
  },
  NOVELIS_REAR: {
    type: "LLEGADA",
    label: "Parte trasera del camión desde lejos",
    instruction: "Toma una fotografía de la parte trasera del camión desde una distancia adecuada."
  },
  NOVELIS_SEAL: {
    type: "LLEGADA",
    label: "Precintos de cerca",
    instruction: "Toma una fotografía de cerca donde se vean claramente los precintos."
  },
  NOVELIS_OPEN_SIDE: {
    type: "LLEGADA",
    label: "Costado con la lona abierta",
    instruction: "Toma una fotografía del costado con la lona abierta, mostrando cómo llegaron los paquetes."
  },
  NOVELIS_RECEIPT: {
    type: "LLEGADA",
    label: "Colilla de recepción de NOVELIS",
    instruction: "Toma una fotografía clara y legible de la colilla de recepción de NOVELIS."
  }
});

export const V2_EVIDENCE_CODES = Object.freeze({
  FRONTERA: Object.freeze(["ADUANA_ENTRY"]),
  SALIDA: Object.freeze(["AGESA_FRONT", "AGESA_REAR", "AGESA_SIDE", "AGESA_SEAL"]),
  LLEGADA: Object.freeze([
    "NOVELIS_FRONT",
    "NOVELIS_REAR",
    "NOVELIS_SEAL",
    "NOVELIS_OPEN_SIDE",
    "NOVELIS_RECEIPT"
  ])
});

const isUniqueStringList = (value) =>
  Array.isArray(value) &&
  value.every((item) => typeof item === "string") &&
  new Set(value).size === value.length;

const hasSameValues = (actual, expected) =>
  isUniqueStringList(actual) &&
  actual.length === expected.length &&
  expected.every((item) => actual.includes(item));

export function getV2RequirementError(trip, stageType) {
  if (trip?.photoRequirementVersion !== 2) {
    return "La versión de requisitos fotográficos del viaje no es compatible. Actualiza la información antes de continuar.";
  }

  const expectedCodes = V2_EVIDENCE_CODES[stageType];
  if (!expectedCodes) {
    return "No se reconoce la etapa fotográfica de este viaje. Reintenta la consulta.";
  }

  const requirements = trip.photoRequirements;
  const evidence = trip.photoEvidence;
  const requiredStage = requirements?.stages?.find((stage) => stage.type === stageType);
  const evidenceStage = evidence?.stages?.find((stage) => stage.type === stageType);

  if (
    requirements?.version !== 2 ||
    evidence?.version !== 2 ||
    !requiredStage ||
    !evidenceStage ||
    !Array.isArray(evidenceStage.requiredEvidenceCodes) ||
    !Array.isArray(evidenceStage.registeredEvidenceCodes) ||
    !Array.isArray(evidenceStage.missingEvidenceCodes)
  ) {
    return "No se recibieron los requisitos fotográficos efectivos de este viaje. Reintenta la consulta.";
  }

  const registeredCodes = evidenceStage.registeredEvidenceCodes;
  const missingCodes = evidenceStage.missingEvidenceCodes;
  const codeSetsAreConsistent =
    isUniqueStringList(registeredCodes) &&
    isUniqueStringList(missingCodes) &&
    registeredCodes.every((code) => expectedCodes.includes(code)) &&
    missingCodes.every((code) => expectedCodes.includes(code)) &&
    !registeredCodes.some((code) => missingCodes.includes(code)) &&
    hasSameValues([...registeredCodes, ...missingCodes], expectedCodes);

  if (
    !hasSameValues(evidenceStage.requiredEvidenceCodes, expectedCodes) ||
    expectedCodes.some((code) => PHOTO_EVIDENCE_DETAILS[code]?.type !== stageType) ||
    evidenceStage.requiredCount !== expectedCodes.length ||
    requiredStage.requiredCount !== evidenceStage.requiredCount ||
    evidenceStage.registeredCount !== registeredCodes.length ||
    evidenceStage.missingCount !== missingCodes.length ||
    !Number.isInteger(evidenceStage.photoCount) ||
    evidenceStage.photoCount < registeredCodes.length ||
    !codeSetsAreConsistent
  ) {
    return "Los requisitos fotográficos recibidos no coinciden con el contrato de esta etapa. Reintenta la consulta o solicita revisión.";
  }

  return null;
}

export function formatPhotoDateTime(value) {
  if (typeof value !== "string" || !value.trim()) return null;
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return null;

  const formattedDate = new Intl.DateTimeFormat("es-BO", {
    timeZone: "America/La_Paz",
    day: "2-digit",
    month: "2-digit",
    year: "numeric"
  }).format(date);
  const formattedTime = new Intl.DateTimeFormat("en-US", {
    timeZone: "America/La_Paz",
    hour: "2-digit",
    minute: "2-digit",
    hour12: true
  }).format(date);

  return `${formattedDate} · ${formattedTime}`;
}

export function formatPhotoUploadTime(value) {
  if (typeof value !== "string" || !value.trim()) return null;
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return null;

  return new Intl.DateTimeFormat("en-US", {
    timeZone: "America/La_Paz",
    hour: "numeric",
    minute: "2-digit",
    hour12: true
  }).format(date);
}
