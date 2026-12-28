import { readFileSync, readdirSync } from 'node:fs';

const backend = new URL('../src/VoltManager/', import.meta.url);

function readParts(directories, include) {
  return directories.flatMap(directory => {
    const root = new URL(directory, backend);
    return readdirSync(root).filter(include).map(file => readFileSync(new URL(file, root), 'utf8'));
  }).join('\n');
}

export function readMainWindow() {
  return readParts(['Shell/', 'WebView/', 'Features/Gaming/', 'Features/Updates/'],
    file => file.startsWith('MainWindow.') && file.endsWith('.cs'));
}

export function readWidgetWindow() {
  return readParts(['Features/Widgets/'],
    file => file.startsWith('WidgetWindow') && file.endsWith('.cs') || file === 'WidgetNativeBackdrop.cs');
}
