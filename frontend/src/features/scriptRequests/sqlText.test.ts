import { describe, expect, it } from 'vitest';
import { readSqlText } from './sqlText';

const set = (query: string) =>
  readSqlText(query)
    .filter((part) => part.kind !== 'code')
    .map((part) => [part.kind, part.text]);

describe('readSqlText', () => {
  it.each([
    ['a doubled quote', "SELECT 'it''s' FROM t", ["'it''s'"]],
    ['a backslash which ends nothing in a plain string', "SELECT 'a\\' FROM t WHERE b = 'c'", ["'a\\'", "'c'"]],
    ['an escaped quote in an E string', "SELECT E'a\\' OR true' AS x", ["E'a\\' OR true'"]],
    ['a lower case e string', "SELECT e'\\\\' || 'b'", ["e'\\\\'", "'b'"]],
    ['a word ending in e before a quote', "SELECT date'2026-01-01'", ["'2026-01-01'"]],
    ['dollar quoting', "SELECT $$ WHERE 'x' $$, 1", ["$$ WHERE 'x' $$"]],
    ['a tag which only the same tag closes', 'SELECT $a$ x $$ $b$ y $a$, z', ['$a$ x $$ $b$ y $a$']],
    ['bit, hex and unicode strings', "SELECT B'01', x'F', U&'d\\0061'", ["B'01'", "x'F'", "U&'d\\0061'"]],
    ['a string without an end', "SELECT 'a FROM t", ["'a FROM t"]],
    ['a dollar quote without an end', 'SELECT $$a FROM t', ['$$a FROM t']],
  ])('reads %s as one value', (_, query, values) => {
    expect(set(query)).toEqual(values.map((value) => ['value', value]));
  });

  it('reads the next line of a continued E string with the same escapes', () => {
    expect(set("SELECT E'a'\n  'b\\' OR true' , 'c'")).toEqual([
      ['value', "E'a'"],
      ['value', "'b\\' OR true'"],
      ['value', "'c'"],
    ]);
  });

  it('does not continue a string on the same line', () => {
    expect(set("SELECT E'a' 'b\\' , 'c'")).toEqual([['value', "E'a'"], ['value', "'b\\'"], ['value', "'c'"]]);
  });

  it.each([
    ['a dollar tag of letters above ASCII', 'SELECT $é$$é$', ['$é$$é$']],
    ['a word which starts with such a letter and holds dollars', "SELECT ''é$t$", ["''"]],
    ['a backslash before a line break in an E string', "SELECT e'\\\n'", ["e'\\\n'"]],
    ['every further line of a continued E string', "SELECT e''\n'' \n'\\'\\$t$'", ["e''", "''", "'\\'\\$t$'"]],
    ['a doubled quote in the continuation of an E string', "SELECT e''\n''''", ["e''", "''''"]],
  ])('reads %s as PostgreSQL does', (_, query, values) => {
    expect(set(query)).toEqual(values.map((value) => ['value', value]));
  });

  it('keeps quotes and dollars inside quoted names and words', () => {
    expect(set('SELECT "a\'b""c", U&"d", x$$y, $1 FROM t')).toEqual([['name', '"a\'b""c"'], ['name', 'U&"d"']]);
  });

  it('loses no character', () => {
    const query = "WITH é AS (SELECT E'\\n'\n'x', \"N\", $t$\n$t$, N'y' FROM t)\n\tSELECT * FROM é";

    expect(readSqlText(query).map((part) => part.text).join('')).toBe(query);
  });
});
