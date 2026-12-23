import { test } from 'node:test';
import assert from 'node:assert/strict';
import { parseTheme, resolveTheme } from '../src/theme.ts';

test('theme preference rejects invalid stored values and honors explicit selection', () => {
  for (const value of [null, undefined, '', 'unknown', false, 1]) assert.equal(parseTheme(value), 'system');
  for (const value of ['system','light','dark']) assert.equal(parseTheme(value), value);
  assert.equal(resolveTheme('system', true), 'dark');
  assert.equal(resolveTheme('system', false), 'light');
  assert.equal(resolveTheme('light', true), 'light');
  assert.equal(resolveTheme('dark', false), 'dark');
});
