import metadata from '../src/VoltManager/wwwroot/js/i18n/metadata.js';
import { loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';

const namespaces = {};
await Promise.all(Object.keys(metadata).map(async language => {
    const catalogs = await loadSurfaceCatalogs(language, 'dashboard');
    for (const [name, strings] of Object.entries(catalogs)) {
        (namespaces[name] ??= {})[language] = strings;
    }
}));

export { metadata, namespaces };
