(function () {
    'use strict';
    window.VM_ASSET_VERSION = '20261220-4';
    window.VM_ASSET_URL = function (path) {
        return path + '?v=' + encodeURIComponent(window.VM_ASSET_VERSION);
    };
})();
