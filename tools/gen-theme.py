"""Generates Bonobo.Git.Server/Content/theme.css: colour variables for the light and dark themes,
Pure overrides that use them, and code highlighting (replacing highlight.js's github.css).
Run from the repository root (python tools/gen-theme.py) after changing a colour.  The dark palette is emitted twice: for data-theme="dark", and for
data-theme="auto" inside the prefers-color-scheme: dark media query."""

LIGHT = [
    ('bg', '#ffffff'), ('text', '#333333'), ('text-soft', '#555555'), ('muted', '#777777'),
    ('link', '#4183c4'), ('link-alt', '#800000'), ('accent', '#0078e7'), ('on-accent', '#ffffff'),
    ('border', '#dddddd'), ('border-light', '#eaeaea'), ('border-faint', '#f2f2f2'),
    ('surface', '#f6f8fa'), ('surface-raised', '#ffffff'), ('header-grad-1', '#fafafa'), ('header-grad-2', '#eaeaea'),
    ('error', '#a94442'), ('error-bg', '#fdf7f7'), ('success', '#009900'), ('success-bg', '#f2f9ef'),
    ('selected-bg', '#e8f1fc'), ('drop-hover-bg', '#d4e6fa'), ('accent-soft', '#b8cfe8'), ('accent-text', '#224455'),
    ('badge-bg', '#eef5fc'), ('tag-bg', '#94bed6'),
    ('topbar-bg', '#2d3e50'), ('topbar-text', '#ffffff'), ('topbar-hover', '#aecfe5'),
    ('nav-bg', '#f6f8fa'), ('nav-text', '#333333'), ('nav-hover', '#e9eef4'), ('nav-active-bg', '#e1ecf8'), ('nav-active-text', '#1d4f86'),
    ('input-bg', '#ffffff'), ('input-border', '#cccccc'), ('button-bg', '#e6e6e6'), ('button-text', 'rgba(0, 0, 0, 0.8)'),
    ('shadow', 'rgba(0, 0, 0, 0.25)'), ('backdrop', 'rgba(0, 0, 0, 0.35)'),
    # code highlighting (github.css)
    ('code-bg', '#f8f8f8'), ('hl-text', '#333333'), ('hl-comment', '#999988'), ('hl-keyword', '#333333'), ('hl-number', '#008080'),
    ('hl-string', '#dd1144'), ('hl-title', '#990000'), ('hl-type', '#445588'), ('hl-tag', '#000080'), ('hl-regexp', '#009926'),
    ('hl-symbol', '#990073'), ('hl-builtin', '#0086b3'), ('hl-meta', '#999999'), ('hl-deletion', '#ffdddd'), ('hl-addition', '#ddffdd'),
]

DARK = [
    ('bg', '#0f1419'), ('text', '#e1e6eb'), ('text-soft', '#c3cbd3'), ('muted', '#8b949e'),
    ('link', '#58a6ff'), ('link-alt', '#ff8f87'), ('accent', '#2f81f7'), ('on-accent', '#ffffff'),
    ('border', '#3a424c'), ('border-light', '#2a3038'), ('border-faint', '#20262d'),
    ('surface', '#161b22'), ('surface-raised', '#1c2128'), ('header-grad-1', '#1c2128'), ('header-grad-2', '#161b22'),
    ('error', '#ff7b72'), ('error-bg', '#2d1517'), ('success', '#3fb950'), ('success-bg', '#11271a'),
    ('selected-bg', '#1c2d45'), ('drop-hover-bg', '#22416b'), ('accent-soft', '#3a6496'), ('accent-text', '#a8cbf2'),
    ('badge-bg', '#1a2636'), ('tag-bg', '#2f5f80'),
    ('topbar-bg', '#161b22'), ('topbar-text', '#e1e6eb'), ('topbar-hover', '#79b8ff'),
    ('nav-bg', '#12171e'), ('nav-text', '#c3cbd3'), ('nav-hover', '#1b222b'), ('nav-active-bg', '#1c2d45'), ('nav-active-text', '#e1e6eb'),
    ('input-bg', '#0d1117'), ('input-border', '#3d444d'), ('button-bg', '#262d36'), ('button-text', '#e1e6eb'),
    ('shadow', 'rgba(0, 0, 0, 0.6)'), ('backdrop', 'rgba(0, 0, 0, 0.6)'),
    ('code-bg', '#161b22'), ('hl-text', '#e1e6eb'), ('hl-comment', '#8b949e'), ('hl-keyword', '#ff7b72'), ('hl-number', '#79c0ff'),
    ('hl-string', '#a5d6ff'), ('hl-title', '#d2a8ff'), ('hl-type', '#ffa657'), ('hl-tag', '#7ee787'), ('hl-regexp', '#7ee787'),
    ('hl-symbol', '#ffa657'), ('hl-builtin', '#79c0ff'), ('hl-meta', '#8b949e'), ('hl-deletion', '#4a1c1f'), ('hl-addition', '#143d22'),
]

assert [k for k, _ in LIGHT] == [k for k, _ in DARK], 'the palettes must define the same variables'


def block(selector, palette, scheme, indent=''):
    lines = [indent + selector + ' {', indent + '    color-scheme: %s;' % scheme]
    lines += [indent + '    --%s: %s;' % (k, v) for k, v in palette]
    lines.append(indent + '}')
    return '\n'.join(lines)


RULES = r'''
/* ---- Base ---- */
html, body { background: var(--bg); color: var(--text); }

/* ---- Pure overrides ---- */
.pure-button { background-color: var(--button-bg); color: var(--button-text); }
.pure-button-primary, a.pure-button-primary { background-color: var(--accent); color: var(--on-accent); }
.pure-button[disabled], .pure-button-disabled { opacity: 0.45; }
.pure-form input[type="text"], .pure-form input[type="password"], .pure-form input[type="email"], .pure-form input[type="url"],
.pure-form input[type="date"], .pure-form input[type="month"], .pure-form input[type="time"], .pure-form input[type="datetime"],
.pure-form input[type="datetime-local"], .pure-form input[type="week"], .pure-form input[type="number"], .pure-form input[type="search"],
.pure-form input[type="tel"], .pure-form input[type="color"], .pure-form select, .pure-form textarea, select, textarea,
input:not([type="checkbox"]):not([type="radio"]):not([type="submit"]):not([type="button"]):not([type="file"]) {
    background-color: var(--input-bg); color: var(--text); border-color: var(--input-border); box-shadow: none;
}
.pure-form input:focus, .pure-form select:focus, .pure-form textarea:focus { border-color: var(--accent); }
.pure-form input[readonly], .pure-form select[readonly], .pure-form textarea[readonly],
.pure-form input[disabled], .pure-form select[disabled], .pure-form textarea[disabled] { background-color: var(--surface); color: var(--muted); }
.pure-form legend { color: var(--text); border-bottom-color: var(--border-light); }
.pure-table { color: var(--text); }
.pure-table thead { color: var(--text); }
.pure-table-odd td, .pure-table-striped tr:nth-child(2n-1) td { background-color: var(--surface); }
.pure-menu.pure-menu-open, .pure-menu.pure-menu-horizontal li .pure-menu-children { background: var(--bg); border-color: var(--border-light); }
.pure-menu .pure-menu-open { background: var(--border-light); }
.pure-menu li a:hover, .pure-menu li a:focus { background: var(--nav-hover); }
.pure-menu li.pure-menu-disabled a:hover, .pure-menu li.pure-menu-disabled a:focus { background: var(--bg); color: var(--muted); }
dialog { background: var(--surface-raised); color: var(--text); }

/* ---- Code highlighting (replaces highlight.js github.css, through the variables above) ---- */
.hljs { display: block; overflow-x: auto; padding: 0.5em; color: var(--hl-text); background: var(--code-bg); }
.hljs-comment, .hljs-quote { color: var(--hl-comment); font-style: italic; }
.hljs-keyword, .hljs-selector-tag, .hljs-subst { color: var(--hl-keyword); font-weight: bold; }
.hljs-number, .hljs-literal, .hljs-variable, .hljs-template-variable, .hljs-tag .hljs-attr { color: var(--hl-number); }
.hljs-string, .hljs-doctag { color: var(--hl-string); }
.hljs-title, .hljs-section, .hljs-selector-id { color: var(--hl-title); font-weight: bold; }
.hljs-subst { font-weight: normal; }
.hljs-type, .hljs-class .hljs-title { color: var(--hl-type); font-weight: bold; }
.hljs-tag, .hljs-name, .hljs-attribute { color: var(--hl-tag); font-weight: normal; }
.hljs-regexp, .hljs-link { color: var(--hl-regexp); }
.hljs-symbol, .hljs-bullet { color: var(--hl-symbol); }
.hljs-built_in, .hljs-builtin-name { color: var(--hl-builtin); }
.hljs-meta { color: var(--hl-meta); font-weight: bold; }
.hljs-deletion { background: var(--hl-deletion); }
.hljs-addition { background: var(--hl-addition); }
.hljs-emphasis { font-style: italic; }
.hljs-strong { font-weight: bold; }
'''

out = ['/* Colour themes.  Generated by tools/gen-theme.py (edit the palettes there, not this file); light is the default, dark applies with',
       '   data-theme="dark" on the html element, or with data-theme="auto" when the operating system is',
       '   in dark mode.  Every colour in the site styles is one of these variables. */',
       block(':root', LIGHT, 'light'),
       block('html[data-theme="dark"]', DARK, 'dark'),
       '@media (prefers-color-scheme: dark) {',
       block('html[data-theme="auto"]', DARK, 'dark', '    '),
       '}',
       RULES]
open('Bonobo.Git.Server/Content/theme.css', 'w', encoding='utf-8', newline='\r\n').write('\n'.join(out))
print('theme.css written:', len(LIGHT), 'variables')
