// The navigation pane: the menu button collapses it to icons on wide screens (remembered in this
// browser) and slides it in and out on narrow screens.
(function () {
    var button = document.querySelector('.nav-toggle');
    if (!button) {
        return;
    }
    var html = document.documentElement;
    var backdrop = document.querySelector('.nav-backdrop');
    var narrow = window.matchMedia('(max-width: 800px)');

    function update() {
        var expanded = narrow.matches ? html.classList.contains('nav-open') : !html.classList.contains('nav-collapsed');
        button.setAttribute('aria-expanded', expanded ? 'true' : 'false');
        if (backdrop) {
            backdrop.hidden = !(narrow.matches && html.classList.contains('nav-open'));
        }
    }

    function closeSlideOut() {
        html.classList.remove('nav-open');
        update();
    }

    button.addEventListener('click', function () {
        if (narrow.matches) {
            html.classList.toggle('nav-open');
        } else {
            var collapsed = html.classList.toggle('nav-collapsed');
            try { localStorage.setItem('bonobo-nav', collapsed ? 'collapsed' : 'expanded'); } catch (e) { }
        }
        update();
    });

    if (backdrop) {
        backdrop.addEventListener('click', closeSlideOut);
    }
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape' && html.classList.contains('nav-open')) {
            closeSlideOut();
            button.focus();
        }
    });
    if (narrow.addEventListener) {
        narrow.addEventListener('change', closeSlideOut);
    }
    update();
})();

// Appearance on the profile page: show a choice as soon as it is made (Save keeps it).
(function () {
    document.addEventListener('change', function (e) {
        var target = e.target;
        if (!target.getAttribute) {
            return;
        }
        var root = document.documentElement;
        var theme = target.getAttribute('data-theme-preview');
        if (theme) {
            root.setAttribute('data-theme', theme);
        }
        var variable = target.getAttribute('data-appearance-var');
        if (variable) {
            root.style.setProperty(variable, target.value + (target.getAttribute('data-appearance-unit') || ''));
        }
        var className = target.getAttribute('data-appearance-class');
        if (className) {
            root.classList.toggle(className, target.checked);
        }
    });
})();
