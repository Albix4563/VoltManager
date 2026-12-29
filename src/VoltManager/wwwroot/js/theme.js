(function () {
    const allowedThemeColors = ['blue', 'black', 'white'];
    const paletteKeys = [
        'background', 'surface', 'surfaceElevated', 'primary', 'secondary',
        'hover', 'text', 'mutedText', 'border', 'onPrimary',
    ];

    function normalize(themeColor) {
        const value = typeof themeColor === 'string' ? themeColor.trim().toLowerCase() : '';
        return allowedThemeColors.includes(value) ? value : 'blue';
    }

    function isSafePalette(palette) {
        return !!palette && paletteKeys.every(key =>
            typeof palette[key] === 'string' && /^#[0-9a-f]{6}$/i.test(palette[key]));
    }

    function toRgbChannels(hex) {
        const value = String(hex || '').replace('#', '');
        if (!/^[0-9a-f]{6}$/i.test(value)) return '37 99 235';
        return [0, 2, 4]
            .map(index => Number.parseInt(value.slice(index, index + 2), 16))
            .join(' ');
    }

    function applyPalette(palette) {
        if (!isSafePalette(palette)) return false;

        const root = document.documentElement.style;
        root.setProperty('--vm-bg', palette.background);
        root.setProperty('--vm-bg-deep', palette.background);
        root.setProperty('--vm-surface', palette.surface);
        root.setProperty('--vm-surface-low', palette.surface);
        root.setProperty('--vm-surface-high', palette.surfaceElevated);
        root.setProperty('--vm-panel', palette.surface);
        root.setProperty('--vm-card', palette.surfaceElevated);
        root.setProperty('--vm-border', palette.border);
        root.setProperty('--vm-border-strong', palette.secondary);
        root.setProperty('--vm-text', palette.text);
        root.setProperty('--vm-muted', palette.mutedText);
        root.setProperty('--vm-muted-soft', palette.mutedText);
        root.setProperty('--vm-accent', palette.primary);
        root.setProperty('--vm-accent-dim', palette.secondary);
        root.setProperty('--vm-accent-hover', palette.hover);
        root.setProperty('--vm-accent-text', palette.onPrimary);
        root.setProperty('--vm-on-accent', palette.onPrimary);
        root.setProperty('--vm-accent-rgb', toRgbChannels(palette.primary));

        // Legacy Material-style tokens are still consumed by the reorganized UI.
        // Keep them explicitly synchronized across Midnight Blue, Black, and White.
        root.setProperty('--md-sys-color-background', palette.background);
        root.setProperty('--md-sys-color-surface', palette.surface);
        root.setProperty('--md-sys-color-surface-container-lowest', palette.background);
        root.setProperty('--md-sys-color-surface-container-low', palette.surface);
        root.setProperty('--md-sys-color-surface-container', palette.surface);
        root.setProperty('--md-sys-color-surface-container-high', palette.surfaceElevated);
        root.setProperty('--md-sys-color-surface-container-highest', palette.surfaceElevated);
        root.setProperty('--md-sys-color-on-surface', palette.text);
        root.setProperty('--md-sys-color-on-surface-variant', palette.mutedText);
        root.setProperty('--md-sys-color-outline', palette.border);
        root.setProperty('--md-sys-color-outline-variant', palette.border);
        root.setProperty('--md-sys-color-secondary', palette.secondary);
        root.setProperty('--md-sys-color-secondary-container', palette.primary);
        root.setProperty('--md-sys-color-on-secondary-container', palette.onPrimary);
        return true;
    }

    function apply(themeColor, palette) {
        const normalized = normalize(themeColor);
        const catalog = window.__voltThemeCatalog || {};
        let resolvedPalette = palette || catalog[normalized];
        let appliedTheme = normalized;

        if (!isSafePalette(resolvedPalette)) {
            appliedTheme = 'blue';
            resolvedPalette = catalog.blue;
        }

        if (isSafePalette(resolvedPalette)) {
            document.documentElement.dataset.themeColor = appliedTheme;
            if (document.documentElement.style) {
                document.documentElement.style.colorScheme = appliedTheme === 'white' ? 'light' : 'dark';
            }
            applyPalette(resolvedPalette);
        }
        return appliedTheme;
    }

    window.VoltTheme = {
        normalize,
        isSafePalette,
        apply,
    };

    // MainWindow injects ThemeWebState before the HTML document is parsed. Use
    // that native source of truth for the first paint; the hard-coded Blue data
    // attribute remains only as a defensive fallback if bootstrap registration
    // fails or the page is opened outside the desktop host.
    const bootstrapState = window.__voltThemeState || null;
    apply(
        bootstrapState && bootstrapState.themeColor
            ? bootstrapState.themeColor
            : document.documentElement.dataset.themeColor,
        bootstrapState && bootstrapState.palette);
})();
