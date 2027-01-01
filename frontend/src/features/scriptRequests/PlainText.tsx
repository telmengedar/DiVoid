import { Fragment } from 'react';

const HIDDEN = /((?!\t|\n|\r\n| |(?<=\p{Extended_Pictographic})[\uFE0E\uFE0F]|(?<=[\d#*])\uFE0F\u20E3)[\p{Cc}\p{Cf}\p{Default_Ignorable_Code_Point}\p{Zs}\p{Zl}\p{Zp}\u2800])/gu;
const BLANKS = /(\t|(?<! ) +(?=\r?$))/;

function nameOf(character: string): string {
  return `[U+${(character.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}]`;
}

function Named({ characters }: { characters: string }) {
  return (
    <mark className="rounded bg-amber-200 px-0.5 text-amber-950 dark:bg-amber-800 dark:text-amber-100">
      {Array.from(characters, nameOf).join('')}
    </mark>
  );
}

interface PlainTextProps {
  /** The text. */
  text: string;
  /** Whether tabs and blanks at the end of a line are named too, for texts which are compared. */
  nameBlanks?: boolean;
}

/** Shows text from others in stored order, with invisible and direction-control characters named.
 * @param props The text and how to show its blanks.
 */
export function PlainText({ text, nameBlanks = false }: PlainTextProps) {
  return (
    <bdo dir="ltr">
      {(nameBlanks ? text.split(BLANKS) : [text]).map((piece, place) =>
        place % 2 === 0 ? (
          <Fragment key={place}>
            {piece.split(HIDDEN).map((part, index) => (index % 2 === 0 ? part : <Named key={index} characters={part} />))}
          </Fragment>
        ) : (
          <Named key={place} characters={piece} />
        ),
      )}
    </bdo>
  );
}
