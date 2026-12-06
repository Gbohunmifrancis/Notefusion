"use client";

/**
 * A country's flag as a small picture (`public/flags/<CODE>.svg`, country-flag-icons 3x2, MIT, its notice beside them).
 * The flag emoji were dropped: Windows draws the regional indicator letters, not the flag. Anything that is not two
 * letters ("Other", null) draws nothing, and a code with no picture hides itself.
 */
export function CountryFlag({ code, className }: { code: string | null | undefined; className?: string }) {
  if (!code || !/^[A-Za-z]{2}$/.test(code)) return null;
  return (
    // A plain <img>: a few hundred bytes of local SVG gain nothing from next/image (and the export has no optimiser).
    <img
      src={`/flags/${code.toUpperCase()}.svg`}
      alt=""
      aria-hidden="true"
      width={15}
      height={10}
      draggable={false}
      onError={(e) => (e.currentTarget.style.display = "none")}
      className={`inline-block shrink-0 rounded-[2px] align-[-1px] shadow-[0_0_0_0.5px_rgba(0,0,0,0.18)] ${className ?? ""}`}
      style={{ width: 15, height: 10 }}
    />
  );
}

/** The code with its flag before it, "[flag] NG"; the code alone when it has no flag. */
export function CountryCode({ code }: { code: string }) {
  return (
    <span className="inline-flex items-center gap-1 whitespace-nowrap">
      <CountryFlag code={code} />
      {/^[A-Za-z]{2}$/.test(code) ? code.toUpperCase() : code}
    </span>
  );
}
