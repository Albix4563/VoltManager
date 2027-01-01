import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import test from 'node:test';
import { loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import metadata from '../src/VoltManager/wwwroot/js/i18n/metadata.js';

const root = new URL('../src/VoltManager/wwwroot/js/i18n/', import.meta.url);
const sections = readdirSync(new URL('sections/', root), { withFileTypes: true })
  .filter(entry => entry.isDirectory()).map(entry => entry.name).sort();
const readCatalog = async file => (await import(new URL(file, root))).default;

for (const language of Object.keys(metadata)) {
  test(`every physical translation has one owner and survives loading (${language})`, async () => {
    const expected = {};
    const owners = new Map();
    const catalogs = [
      ['core', { core: await readCatalog(`core/${language}.js`) }],
      ...await Promise.all(sections.map(async section =>
        [section, await readCatalog(`sections/${section}/${language}.js`)])),
    ];
    for (const [section, namespaces] of catalogs) {
      for (const [namespace, entries] of Object.entries(namespaces)) {
        const strings = expected[namespace] ??= {};
        for (const [key, value] of Object.entries(entries)) {
          const id = `${namespace}.${key}`;
          assert.ok(!Object.hasOwn(strings, key), `${id} in both ${owners.get(id)} and ${section}`);
          strings[key] = value;
          owners.set(id, section);
        }
      }
    }
    assert.deepEqual(await loadSurfaceCatalogs(language, 'dashboard'), expected);
    // One static view label, one dynamically assembled label and two shared spellings.
    assert.equal(owners.get('uiReorganization.automations_title'), 'automations');
    assert.equal(owners.get('power.level_confirmed'), 'automations');
    assert.equal(owners.get('core.adv_boost_6'), 'power-plans');
    assert.equal(owners.get('core.power_title'), 'power-plans');
    assert.equal(owners.get('uiReorganization.power_title'), 'power-plans');
  });
}
