window.VoltFont = (function() {
    const fonts = {
        'inter': 'Inter, system-ui, -apple-system, sans-serif',
        'segoe-ui': '"Segoe UI", system-ui, -apple-system, sans-serif',
        'verdana': 'Verdana, Geneva, sans-serif',
        'consolas': 'Consolas, "Courier New", monospace'
    };

    // The Latin families above carry no CJK glyphs, so Chinese text would fall
    // back to whatever font the WebView happens to pick. Insert real Chinese
    // families before the generic tail, keeping the chosen font first.
    const cjkFallback = '"Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans SC"';

    function normalize(key) {
        if (!key || typeof key !== 'string') return 'inter';
        const k = key.trim().toLowerCase();
        return Object.prototype.hasOwnProperty.call(fonts, k) ? k : 'inter';
    }

    function stackFor(key) {
        return fonts[normalize(key)].replace(/,\s*([a-z-]+)$/, ', ' + cjkFallback + ', $1');
    }

    function apply(key) {
        const norm = normalize(key);
        const stack = fonts[norm];
        // Set on both html and body so Tailwind's html{font-family:...} never
        // wins over our runtime choice for elements that inherit from body.
        document.documentElement.style.setProperty('--vm-font-family', stack);
        if (document.body) {
            document.body.style.fontFamily = stack;
        }
        document.documentElement.style.fontFamily = stack;
        return norm;
    }

    return {
        normalize: normalize,
        apply: apply,
        stackFor: stackFor
    };
})();
