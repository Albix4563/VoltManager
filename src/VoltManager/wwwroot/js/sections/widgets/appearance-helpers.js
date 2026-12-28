/** Pure helpers for widget appearance overrides, keyboard roving, and reset-all. */
export function choicePayload(choice, desiredAppearance) {
    return choice === 'global' ? null : Object.assign({}, desiredAppearance || {}, { material: choice });
}

export function rovingIndex(currentIndex, key, length) {
    if (!length) return -1;
    if (key === 'Home') return 0;
    if (key === 'End') return length - 1;
    if (key === 'ArrowLeft' || key === 'ArrowUp') return (currentIndex - 1 + length) % length;
    if (key === 'ArrowRight' || key === 'ArrowDown') return (currentIndex + 1) % length;
    return currentIndex;
}

export function counts(items) {
    const list = Array.isArray(items) ? items : [];
    const overridden = list.filter((item) => !!(item && item.appearance)).length;
    return { globalCount: list.length - overridden, overrideCount: overridden };
}

export function statusText(items, translate, format) {
    const value = counts(items);
    const appliedKey = value.globalCount === 1 ? 'widget_appearance_applied_one' : 'widget_appearance_applied_many';
    const appliedFallback = 'Applicato a {count} widget.';
    const text = format(translate(appliedKey, appliedFallback), { count: value.globalCount });
    if (!value.overrideCount) return text;
    const overrideKey = value.overrideCount === 1 ? 'widget_appearance_custom_one' : 'widget_appearance_custom_many';
    const overrideFallback = value.overrideCount === 1
        ? '{count} usa un materiale personalizzato.'
        : '{count} usano un materiale personalizzato.';
    return text + ' ' + format(translate(overrideKey, overrideFallback), { count: value.overrideCount });
}

export async function resetAll(items, setOverride, refetch) {
    const overridden = (Array.isArray(items) ? items : []).filter((item) => !!(item && item.type && item.appearance));
    let finalState = null;
    try {
        for (let i = 0; i < overridden.length; i++) {
            finalState = await setOverride(overridden[i].type);
        }
        return finalState;
    } catch {
        return await refetch();
    }
}
