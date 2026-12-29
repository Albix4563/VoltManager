// Test-only module; runs in the iframe realm without a host or persistent store.
import { mountGlobalHotkeysUi } from '../../src/VoltManager/wwwroot/js/sections/settings/hotkeys.js';
const synthetic = {};
mountGlobalHotkeysUi(synthetic);
mountGlobalHotkeysUi(synthetic);
document.dispatchEvent(new Event('shortcuts-fixture-ready'));
