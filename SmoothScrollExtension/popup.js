const DEFAULTS = {
    enabled: true,
    animationTimeMs: 550,
    stepSize: 120,
    easing: true,
    shiftHorizontal: true,
    pauseOnCtrl: true,
    pauseOnAlt: true,
    pauseOnZoomSurfaces: true,
    pauseHoldMs: 250,
};

const $ = (id) => document.getElementById(id);

function displayVal(id, value) {
    const el = document.getElementById(id + 'Val');
    if (el) el.textContent = value;
}

// Load settings and populate UI
chrome.storage.sync.get(DEFAULTS, (settings) => {
    $('enabled').checked = settings.enabled;
    $('animationTimeMs').value = settings.animationTimeMs;
    $('stepSize').value = settings.stepSize;
    $('easing').checked = settings.easing;
    $('shiftHorizontal').checked = settings.shiftHorizontal;
    $('zoomProtection').checked = settings.pauseOnCtrl !== false && settings.pauseOnZoomSurfaces !== false;

    displayVal('animationTimeMs', settings.animationTimeMs);
    displayVal('stepSize', settings.stepSize);
});

// Save on any change
function save() {
    const animMs = parseInt($('animationTimeMs').value);
    const step = parseInt($('stepSize').value);

    chrome.storage.sync.set({
        enabled: $('enabled').checked,
        animationTimeMs: animMs,
        stepSize: step,
        easing: $('easing').checked,
        shiftHorizontal: $('shiftHorizontal').checked,
        pauseOnCtrl: $('zoomProtection').checked,
        pauseOnAlt: $('zoomProtection').checked,
        pauseOnZoomSurfaces: $('zoomProtection').checked,
        pauseHoldMs: 250,
    });

    displayVal('animationTimeMs', animMs);
    displayVal('stepSize', step);
}

document.querySelectorAll('input').forEach((el) => {
    el.addEventListener('input', save);
    el.addEventListener('change', save);
});

// Open chrome://flags when clicking the tip link
$('openFlags').addEventListener('click', () => {
    chrome.tabs.create({ url: 'chrome://flags/#smooth-scrolling' });
});
