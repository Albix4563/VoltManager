"""Measure reachable original controls across local tabs, not just the first panel's DOM."""
from playwright.sync_api import expect

GROUPS = {'advanced', 'gaming', 'general', 'source'}
# These three one-to-one navigation affordances were disclosures before the index.
# A caller can compare the original build and the candidate using the same probe.
DISCLOSURES = {'detection':'heavy-settings', 'idle':'idle-settings', 'rules':'heavy-rules'}
PROBE = """(root,disclosures)=>{
  const available=[], legacy=[];
  for(const node of root.querySelectorAll('button,input,select,summary,[role=switch],[role=button]')) {
    if(!node.checkVisibility() || !node.getClientRects().length) continue;
    const nav=node.closest('[data-vm-detail-list]');
    let key;
    if(nav) {
      if(nav.dataset.vmDetailList!=='gaming') continue;
      key='section:'+disclosures[node.dataset.vmDetailTab];
    } else if(node.tagName==='SUMMARY') key='section:'+node.parentElement.id;
    else if(node.id) key=node.id;
    else if(node.hasAttribute('data-hotkey-field')) key='hotkey:'+node.dataset.hotkeyField;
    else if(node.matches('button.heavy-rules-add[data-list]')) key='application-rule:'+node.dataset.list;
    else throw Error('New control needs an inventory key: '+node.outerHTML.slice(0,200));
    if(available.includes(key)) throw Error('Duplicate original control: '+key);
    available.push(key);
    // Keep the historical closed-disclosures count in addition to the complete
    // reachable inventory; do not lower or replace an old expected count.
    if(node.matches('button,input,select,summary') &&
       (key.startsWith('section:') || !node.closest('#heavy-settings,#idle-settings,#heavy-rules'))) legacy.push(key);
  }
  return {available,legacy};
}"""


def inventory(scope, group):
    reachable, legacy = set(), set()
    def sample():
        snapshot = scope.evaluate(PROBE, DISCLOSURES)
        reachable.update(snapshot['available'])
        legacy.update(snapshot['legacy'])
    tabs = scope.locator(f'[data-vm-detail-list="{group}"] [role=tab]:visible')
    original = tabs.locator('xpath=self::*[@aria-selected="true"]')
    active = original.get_attribute('id') if original.count() else None
    sample()
    if active:
        for tab in tabs.all():
            tab.click()
            expect(scope.locator('#'+tab.get_attribute('aria-controls'))).to_be_visible()
            sample()
        scope.locator('#'+active).click()
    elif group == 'gaming':
        # The old UI exposed these controls through real, initially closed <details>.
        for section in DISCLOSURES.values():
            summary = scope.locator(f'details#{section}:not([open]) > summary')
            if summary.count():
                summary.click(); sample()
                scope.locator(f'details#{section} > summary').click()
    return sorted(reachable), sorted(legacy)
