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

// The menu on your name in the top bar: opens on click (or Enter/Space/Down), arrow keys move through
// it, Escape or a click elsewhere closes it.
(function () {
    var button = document.getElementById('account-button');
    var menu = document.getElementById('account-items');
    if (!button || !menu) {
        return;
    }
    function items() {
        return Array.prototype.slice.call(menu.querySelectorAll('a'));
    }
    function open(focusIndex) {
        menu.hidden = false;
        button.setAttribute('aria-expanded', 'true');
        if (focusIndex !== undefined) {
            var list = items();
            list[(focusIndex + list.length) % list.length].focus();
        }
    }
    function close(returnFocus) {
        if (menu.hidden) {
            return;
        }
        menu.hidden = true;
        button.setAttribute('aria-expanded', 'false');
        if (returnFocus) {
            button.focus();
        }
    }
    button.addEventListener('click', function () {
        if (menu.hidden) {
            open();
        } else {
            close(false);
        }
    });
    button.addEventListener('keydown', function (e) {
        if (e.key === 'ArrowDown' || e.key === 'Down') {
            e.preventDefault();
            open(0);
        } else if (e.key === 'ArrowUp' || e.key === 'Up') {
            e.preventDefault();
            open(-1);
        }
    });
    menu.addEventListener('keydown', function (e) {
        var list = items();
        var i = list.indexOf(document.activeElement);
        if (e.key === 'ArrowDown' || e.key === 'Down') {
            e.preventDefault();
            list[(i + 1) % list.length].focus();
        } else if (e.key === 'ArrowUp' || e.key === 'Up') {
            e.preventDefault();
            list[(i - 1 + list.length) % list.length].focus();
        } else if (e.key === 'Home') {
            e.preventDefault();
            list[0].focus();
        } else if (e.key === 'End') {
            e.preventDefault();
            list[list.length - 1].focus();
        } else if (e.key === 'Tab') {
            close(false);
        }
    });
    document.addEventListener('keydown', function (e) {
        if ((e.key === 'Escape' || e.key === 'Esc') && !menu.hidden) {
            close(true);
        }
    });
    document.addEventListener('click', function (e) {
        if (!menu.hidden && !button.contains(e.target) && !menu.contains(e.target)) {
            close(false);
        }
    });
})();

// Appearance page: show a choice as soon as it is made (Save keeps it).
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
