const HIDDEN = /((?!\t|\n|\r\n| |(?<=\p{Extended_Pictographic})[\uFE0E\uFE0F]|(?<=[\d#*])\uFE0F\u20E3)[\p{Cc}\p{Cf}\p{Default_Ignorable_Code_Point}\p{Zs}\p{Zl}\p{Zp}\u2800])/gu;

function nameOf(character: string): string {
  return `[U+${(character.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}]`;
}

/** Shows text from others with invisible and direction-control characters named; right-to-left letters still draw right to left.
 * @param text Text to show.
 */
export function PlainText({ text }: { text: string }) {
  return (
    <>
      {text.split(HIDDEN).map((part, index) =>
        index % 2 === 0 ? (
          part
        ) : (
          <mark key={index} className="rounded bg-amber-200 px-0.5 text-amber-950 dark:bg-amber-800 dark:text-amber-100">
            {nameOf(part)}
          </mark>
        ),
      )}
    </>
  );
}
