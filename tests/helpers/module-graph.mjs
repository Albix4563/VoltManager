import { existsSync, readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
export const wwwroot = path.join(root, 'src/VoltManager/wwwroot');
export const jsRoot = path.join(wwwroot, 'js');

export const toRel = filePath => path.relative(jsRoot, filePath).replaceAll(path.sep, '/');

export function stripComments(source) {
  return source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/^\s*\/\/.*$/gm, '');
}

export function extractSpecifiers(source) {
  const clean = stripComments(source);
  const staticSpecs = [];
  const dynamicSpecs = [];
  for (const match of clean.matchAll(/(?:import|export)\s+(?:[\s\S]*?\s+from\s+)?['"]([^'"]+)['"]/g)) {
    staticSpecs.push(match[1]);
  }
  for (const match of clean.matchAll(/\bimport\s*\(\s*['"]([^'"]+)['"]\s*\)/g)) {
    dynamicSpecs.push(match[1]);
  }
  return { staticSpecs, dynamicSpecs };
}

export function pageModuleEntries(htmlFile) {
  const html = readFileSync(path.join(wwwroot, htmlFile), 'utf8');
  return [...html.matchAll(/<script\b[^>]*type="module"[^>]*src="([^"]+)"/g)].map(match => {
    const src = match[1];
    if (src.includes('?')) throw new Error(`${htmlFile}: module script must not contain query string: ${src}`);
    const full = path.join(wwwroot, src);
    if (!existsSync(full)) throw new Error(`${htmlFile}: missing module script ${src}`);
    return full;
  });
}

export function walkGraph(entryFiles, { includeDynamic = true } = {}) {
  const visited = new Set();
  const edges = [];
  const stack = [...entryFiles];

  while (stack.length > 0) {
    const file = stack.pop();
    if (visited.has(file)) continue;
    visited.add(file);

    const source = readFileSync(file, 'utf8');
    const { staticSpecs, dynamicSpecs } = extractSpecifiers(source);
    const specs = includeDynamic ? [...staticSpecs, ...dynamicSpecs] : staticSpecs;

    for (const spec of specs) {
      if (!/^\.\.?\//.test(spec)) throw new Error(`${toRel(file)}: specifier must be relative: ${spec}`);
      if (spec.includes('?')) throw new Error(`${toRel(file)}: specifier must not contain query string: ${spec}`);
      const target = path.resolve(path.dirname(file), spec);
      if (!existsSync(target)) throw new Error(`${toRel(file)}: missing import target ${spec}`);
      edges.push({ from: toRel(file), to: toRel(target), spec });
      if (!visited.has(target)) stack.push(target);
    }
  }

  return { visited: new Set([...visited].map(toRel)), edges };
}

export function listFiles(directory, predicate) {
  return readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const full = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      if (entry.name === 'bin' || entry.name === 'obj') return [];
      return listFiles(full, predicate);
    }
    return predicate(full) ? [full] : [];
  });
}
