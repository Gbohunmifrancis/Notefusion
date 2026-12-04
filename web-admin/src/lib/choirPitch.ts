/**
 * The letter Choir leads' Write starts from: one choir, by name, in English or French. The admin reads and edits it in
 * Mail's Write before sending it by hand; nothing here sends. It says only what is true of the product (the carol pack,
 * Silent Night free, the choir plan) and names no price.
 */

const POSTAL_ADDRESS = "651 N Broad Street, Middletown, DE 19709, USA";

const GENERIC =
  /^(the )?((church|parish|main) )?(choir|chorus|music|chorale)( (department|ministry|team|group))?$|^music ministry$|^choir department$/i;

/** The choir's own name as a letter would use it, or null when the name says nothing ("Choir Department"). */
export function choirName(raw: string): string | null {
  let name = (raw.split(/\s+[|–—-]\s+/)[0] ?? raw).trim();
  name = name.replace(/\s*\([^)]*\)\s*$/, "").trim() || name;
  if (name === name.toUpperCase() && name.length > 6) {
    name = name.toLowerCase().replace(/\b\p{L}/gu, (c) => c.toUpperCase());
  }
  return GENERIC.test(name) ? null : name;
}

export interface ChoirPitch {
  subject: string;
  body: string;
}

export function choirPitch(lead: { name: string; language: string | null }, signedBy = "Gbohunmi Francis"): ChoirPitch {
  const name = choirName(lead.name);
  if (lead.language === "fr") {
    return {
      subject: `Des chants de Noël à quatre voix pour ${name ?? "votre chorale"}`,
      body: [
        name ? `Bonjour à l'équipe de ${name},` : "Bonjour,",
        "",
        `J'ai découvert ${name ?? "votre chorale"} sur votre site et je voulais vous présenter un outil que nous avons créé pour les chorales comme la vôtre.`,
        "",
        "NoteFusion écrit un air en solfa (Tonic Solfa) et en notation sur portée à partir d'un fredonnement, d'un enregistrement ou d'une photo de la partition, et ajoute soprano, alto, ténor et basse. Chaque choriste entend ensuite sa propre voix plus fort que les autres sur son téléphone, ralentie et en boucle sur les mesures difficiles.",
        "",
        "Pour Noël, 79 chants sont prêts à quatre voix, avec une piste de travail pour chaque voix et une partition à imprimer. Douce Nuit (Silent Night) est gratuit pour tous :",
        "https://notefusion.studio/app?view=carols",
        "",
        "L'offre chorale donne tout cela à un chef de chœur et jusqu'à 25 choristes, avec les partitions partagées à toute la chorale :",
        "https://notefusion.studio/app?upgrade=choir",
        "",
        "Pour toute question, ou un chant que vous aimeriez voir à quatre voix, répondez simplement à ce message.",
        "",
        "Bien cordialement,",
        signedBy,
        "Fondateur, NoteFusion",
        "https://notefusion.studio",
        POSTAL_ADDRESS,
        "",
        "Si vous préférez ne plus recevoir de messages de notre part, répondez « non merci » et nous ne vous écrirons plus.",
      ].join("\n"),
    };
  }
  return {
    subject: `Christmas carols in four parts for ${name ?? "your choir"}`,
    body: [
      name ? `Hello ${name} team,` : "Hello,",
      "",
      `I found ${name ?? "your choir"} on your website and wanted to share something we built for choirs like yours.`,
      "",
      "NoteFusion writes a tune out in Tonic Solfa and staff notation from a hum, a recording or a photo of the music, and arranges soprano, alto, tenor and bass under it. Each singer then hears their own part loud and the others soft on their phone, slowed down and looped on the hard bars.",
      "",
      "For Christmas there are 79 carols in four parts, each with a practice track for every voice and a printable sheet. Silent Night is free for anyone to try:",
      "https://notefusion.studio/app?view=carols",
      "",
      "The choir plan gives a director and up to 25 singers all of it, with sheets shared to the whole choir:",
      "https://notefusion.studio/app?upgrade=choir",
      "",
      "If you have a question, or a piece you'd like to see in parts, just reply to this email.",
      "",
      "Warm regards,",
      signedBy,
      "Founder, NoteFusion",
      "https://notefusion.studio",
      POSTAL_ADDRESS,
      "",
      `If you'd rather not hear from us, reply "no thanks" and we won't write again.`,
    ].join("\n"),
  };
}
