// Runs in the isolated app frame, after its bridge has been replaced by the fixture.
import { initPlanHistory } from '../../src/VoltManager/wwwroot/js/sections/power-plans/history.js';
import { initRules } from '../../src/VoltManager/wwwroot/js/sections/automations/rules.js';
initPlanHistory();
initRules();
