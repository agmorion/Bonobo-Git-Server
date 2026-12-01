// Line numbers for code shown in a <pre><code> block (the file view, and the preview in Appearance).
//
// Each line of the file becomes a block of its own whose number is drawn by CSS (::before on
// .code-line, from data-line).  So copying the code copies exactly the file's text, never the numbers,
// and a line that wraps (Appearance: wrap long lines) has its number only on its first screen line.
// Clicking a number links to that line (#L42).  Highlighting runs first, on the whole block, so that
// a comment or string spanning several lines keeps its colour on each of them.
var CodeLines = (function () {
    'use strict';

    // Splits highlighted HTML (text, entities, and highlight.js's <span class="..."> and </span>) into
    // lines.  Spans still open at the end of a line are closed there and opened again on the next line.
    function splitLines(html) {
        var lines = [], open = [], current = '';
        var re = /(<[^>]+>)|([^<]+)/g, m;
        while ((m = re.exec(html)) !== null) {
            if (m[1]) {
                current += m[1];
                if (m[1].charAt(1) === '/') {
                    open.pop();
                } else if (m[1].slice(-2) !== '/>') {
                    open.push(m[1]);
                }
                continue;
            }
            var parts = m[2].split('\n');
            for (var i = 0; i < parts.length; i++) {
                if (i > 0) {
                    lines.push(current + new Array(open.length + 1).join('</span>'));
                    current = open.join('');
                }
                // Windows line ends: the \r would otherwise show as a stray character or space.
                current += i < parts.length - 1 ? parts[i].replace(/\r$/, '') : parts[i];
            }
        }
        lines.push(current);
        return lines;
    }

    function textOf(html) {
        return html.replace(/<[^>]+>/g, '');
    }

    // Numbers the lines of one <pre> (its <code>, if it has one).
    function number(pre) {
        if (pre.classList.contains('code-lines')) {
            return;
        }
        var code = pre.querySelector('code') || pre;
        var lines = splitLines(code.innerHTML);
        // A file that ends with a line end has no line after it.
        if (lines.length > 1 && textOf(lines[lines.length - 1]) === '') {
            lines.pop();
        }
        var out = [];
        for (var i = 0; i < lines.length; i++) {
            // The \n inside each block keeps copied text exact; at the end of a block it adds no empty line.
            out.push('<span class="code-line" id="L' + (i + 1) + '" data-line="' + (i + 1) + '">' + lines[i] + '\n</span>');
        }
        code.innerHTML = out.join('');
        pre.classList.add('code-lines');
        pre.style.setProperty('--line-digits', String(lines.length).length);
        // Copy exactly the selected text of the file: each line block holds its own \n, and browsers
        // might add another line break between blocks of their own accord.
        pre.addEventListener('copy', function (e) {
            var selection = window.getSelection();
            if (!selection || selection.rangeCount === 0 || !e.clipboardData) {
                return;
            }
            var text = '';
            for (var r = 0; r < selection.rangeCount; r++) {
                text += selection.getRangeAt(r).cloneContents().textContent;
            }
            e.clipboardData.setData('text/plain', text);
            e.preventDefault();
        });
        pre.addEventListener('click', function (e) {
            var line = e.target;
            if (!line.classList || !line.classList.contains('code-line')) {
                return;
            }
            // A click left of the text is a click on the number.
            if (e.offsetX < parseFloat(getComputedStyle(line).paddingLeft)) {
                location.hash = line.id;
            }
        });
    }

    // Marks the line named by the address (#L42), which didn't exist yet when the page loaded.
    function markTarget(scroll) {
        var old = document.querySelectorAll('.code-line.target');
        for (var i = 0; i < old.length; i++) {
            old[i].classList.remove('target');
        }
        var match = /^#L(\d+)$/.exec(location.hash);
        var line = match && document.getElementById('L' + match[1]);
        if (line && line.classList.contains('code-line')) {
            line.classList.add('target');
            if (scroll) {
                line.scrollIntoView({ block: 'center' });
            }
        }
    }

    // Highlights (unless the block says nohighlight) and numbers every block the selector finds.
    function highlightAndNumber(selector) {
        var blocks = document.querySelectorAll(selector);
        for (var i = 0; i < blocks.length; i++) {
            var code = blocks[i].querySelector('code');
            if (code && window.hljs && !/\bnohighlight\b/.test(code.className)) {
                window.hljs.highlightBlock(code);
            }
            number(blocks[i]);
        }
        markTarget(true);
    }

    window.addEventListener('hashchange', function () { markTarget(false); });

    return { splitLines: splitLines, number: number, highlightAndNumber: highlightAndNumber };
})();
