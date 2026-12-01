// Group trees: select repositories and groups (checkboxes, Ctrl+click, Shift+click) and move them
// by dragging them onto a group, or with "Move selected...".  Every move is checked by the server
// (GroupController.MoveCheck) and confirmed in a dialog before anything moves (MoveSelected).
(function () {
    var root = document.getElementById('group-move');
    if (!root) {
        return;
    }
    var T = JSON.parse(root.getAttribute('data-strings'));
    var token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    var bar = document.querySelector('.move-bar');
    var count = bar.querySelector('.move-count');
    var topZone = document.querySelector('.move-top-level');
    var dialog = document.querySelector('.move-dialog');
    var lastClicked = null;
    var dragging = null;
    var expandTimer = null, expandRow = null;

    // ---- helpers ----

    function format(text) {
        var args = arguments;
        return text.replace(/\{(\d+)\}/g, function (m, i) { return args[+i + 1]; });
    }

    function el(tag, className, text) {
        var e = document.createElement(tag);
        if (className) { e.className = className; }
        if (text !== undefined && text !== null) { e.textContent = text; }
        return e;
    }

    function toArray(list) { return Array.prototype.slice.call(list); }
    function movableRows() { return toArray(document.querySelectorAll('.group-row.movable')); }
    function selectedRows() { return movableRows().filter(function (r) { return r.classList.contains('move-selected'); }); }
    function isVisible(e) { return e.offsetParent !== null; }
    function kind(row) { return row.getAttribute('data-kind'); }

    function setSelected(row, on) {
        row.classList.toggle('move-selected', on);
        var box = row.querySelector('.move-select');
        if (box) { box.checked = on; }
    }

    function updateBar() {
        var n = selectedRows().length;
        bar.hidden = n === 0;
        count.textContent = format(T.selectedCount, n);
    }

    function selectRange(from, to, on) {
        var visible = movableRows().filter(isVisible);
        var i = visible.indexOf(from), j = visible.indexOf(to);
        if (i < 0 || j < 0) {
            setSelected(to, on);
            return;
        }
        for (var k = Math.min(i, j); k <= Math.max(i, j); k++) {
            setSelected(visible[k], on);
        }
    }

    // ---- selection ----

    document.addEventListener('mousedown', function (e) {
        // Shift+click selects rows, not text.
        if (e.shiftKey && e.target.closest && e.target.closest('.group-row.movable') && !e.target.closest('input')) {
            e.preventDefault();
        }
    });

    document.addEventListener('click', function (e) {
        if (!e.target.closest) { return; }
        var box = e.target.closest('.move-select');
        if (box) {
            var boxRow = box.closest('.group-row');
            if (e.shiftKey && lastClicked && lastClicked !== boxRow) {
                selectRange(lastClicked, boxRow, box.checked);
            } else {
                setSelected(boxRow, box.checked);
            }
            lastClicked = boxRow;
            updateBar();
            return;
        }
        var row = e.target.closest('.group-row.movable');
        if (!row || !(e.ctrlKey || e.metaKey || e.shiftKey)) { return; }
        // Links and buttons keep their own behaviour (Ctrl+click on a link opens a new tab).
        if (e.target.closest('a, button, input')) { return; }
        e.preventDefault();
        if (e.shiftKey && lastClicked) {
            selectRange(lastClicked, row, true);
        } else {
            setSelected(row, !row.classList.contains('move-selected'));
        }
        lastClicked = row;
        updateBar();
    });

    bar.querySelector('.move-clear').addEventListener('click', function () {
        movableRows().forEach(function (r) { setSelected(r, false); });
        lastClicked = null;
        updateBar();
    });

    bar.querySelector('.move-open').addEventListener('click', function () {
        var items = selectedRows();
        if (items.length > 0) { pickDestination(items); }
    });

    // ---- which destinations make sense (the server decides; this only guides) ----

    function takes(target, items) {
        var hasRepositories = items.some(function (r) { return kind(r) === 'repository'; });
        var hasGroups = items.some(function (r) { return kind(r) === 'group'; });
        return (!hasRepositories || target.repositories) && (!hasGroups || target.groups);
    }

    function allAlreadyThere(items, destinationId) {
        return items.every(function (r) { return r.getAttribute('data-parent') === destinationId; });
    }

    /** A group can't go into itself or below itself. */
    function insideDragged(targetPath, items) {
        return items.some(function (r) {
            if (kind(r) !== 'group') { return false; }
            var path = r.getAttribute('data-path');
            return targetPath === path || targetPath.indexOf(path + '/') === 0;
        });
    }

    function rowAccepts(target, items) {
        var id = target.getAttribute('data-id');
        return takes({
            repositories: target.getAttribute('data-takes-repositories') === 'true',
            groups: target.getAttribute('data-takes-groups') === 'true'
        }, items) && !insideDragged(target.getAttribute('data-path'), items) && !allAlreadyThere(items, id);
    }

    function topAccepts(items) {
        return takes({
            repositories: topZone.getAttribute('data-takes-repositories') === 'true',
            groups: topZone.getAttribute('data-takes-groups') === 'true'
        }, items) && !allAlreadyThere(items, '');
    }

    // ---- dragging ----

    function clearTargets() {
        toArray(document.querySelectorAll('.drop-allowed, .drop-hover, .move-dragging')).forEach(function (e) {
            e.classList.remove('drop-allowed', 'drop-hover', 'move-dragging');
        });
        topZone.hidden = true;
        clearTimeout(expandTimer);
        expandRow = null;
    }

    document.addEventListener('dragstart', function (e) {
        var row = e.target.closest && e.target.closest('.group-row.movable');
        if (!row) { return; }
        dragging = row.classList.contains('move-selected') ? selectedRows() : [row];
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', dragging.map(function (r) { return r.getAttribute('data-name'); }).join('\n'));
        if (dragging.length > 1 && e.dataTransfer.setDragImage) {
            var ghost = el('div', 'move-drag-image', format(T.selectedCount, dragging.length));
            document.body.appendChild(ghost);
            e.dataTransfer.setDragImage(ghost, 10, 10);
            setTimeout(function () { ghost.parentNode.removeChild(ghost); }, 0);
        }
        dragging.forEach(function (r) { r.classList.add('move-dragging'); });
        toArray(document.querySelectorAll('.group-row[data-kind="group"]')).forEach(function (target) {
            if (rowAccepts(target, dragging)) { target.classList.add('drop-allowed'); }
        });
        if (topAccepts(dragging)) {
            topZone.hidden = false;
            topZone.classList.add('drop-allowed');
        }
    });

    function dropTarget(e) {
        if (!dragging || !e.target.closest) { return null; }
        return e.target.closest('.group-row.drop-allowed, .move-top-level.drop-allowed');
    }

    document.addEventListener('dragover', function (e) {
        var target = dropTarget(e);
        toArray(document.querySelectorAll('.drop-hover')).forEach(function (h) {
            if (h !== target) { h.classList.remove('drop-hover'); }
        });
        if (!target) { return; }
        e.preventDefault();
        e.dataTransfer.dropEffect = 'move';
        target.classList.add('drop-hover');
        // Hovering over a closed group opens it after a moment, so items can go deeper.
        if (target !== expandRow) {
            clearTimeout(expandTimer);
            expandRow = target;
            var toggle = target.querySelector('.tree-toggle[aria-expanded="false"]');
            if (toggle) {
                expandTimer = setTimeout(function () { toggle.click(); }, 800);
            }
        }
    });

    document.addEventListener('drop', function (e) {
        var target = dropTarget(e);
        if (!target) { return; }
        e.preventDefault();
        var items = dragging;
        var destinationId = target.classList.contains('move-top-level') ? '' : target.getAttribute('data-id');
        clearTargets();
        dragging = null;
        confirmMove(items, destinationId);
    });

    document.addEventListener('dragend', function () {
        clearTargets();
        dragging = null;
    });

    // ---- server ----

    function post(url, items, destinationId) {
        var body = new URLSearchParams();
        body.append('__RequestVerificationToken', token);
        body.append('destinationId', destinationId);
        items.forEach(function (r) {
            body.append(kind(r) === 'group' ? 'groups' : 'repositories', r.getAttribute('data-id'));
        });
        return fetch(url, {
            method: 'POST',
            body: body,
            credentials: 'same-origin',
            headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (response) {
            if (!response.ok) { throw new Error(response.status); }
            return response.json();
        });
    }

    // ---- dialog ----

    function openDialog(title) {
        dialog.querySelector('h2').textContent = title;
        dialog.querySelector('.move-dialog-body').innerHTML = '';
        dialog.querySelector('.move-dialog-buttons').innerHTML = '';
        if (!dialog.open) {
            if (dialog.showModal) { dialog.showModal(); } else { dialog.setAttribute('open', ''); }
        }
        return dialog.querySelector('.move-dialog-body');
    }

    function closeDialog() {
        if (dialog.close) { dialog.close(); } else { dialog.removeAttribute('open'); }
    }

    function button(text, primary, action) {
        var b = el('button', 'pure-button' + (primary ? ' pure-button-primary' : ''), text);
        b.type = 'button';
        b.addEventListener('click', action);
        dialog.querySelector('.move-dialog-buttons').appendChild(b);
        return b;
    }

    function reload() { window.location.reload(); }

    function failed() {
        var body = openDialog(T.failed);
        body.appendChild(el('p', 'summary-error', T.failed));
        button(T.close, true, reload).focus();
    }

    function itemLabel(entry) {
        var cell = el('td');
        var icon = el('i', 'fa ' + (entry.kind === 'group' ? 'fa-folder-o' : 'fa-hdd-o'));
        icon.title = entry.kind === 'group' ? T.group : T.repository;
        cell.appendChild(icon);
        cell.appendChild(document.createTextNode(' ' + entry.name));
        if (entry.kind === 'group' && entry.repositoriesInside > 0) {
            var inside = entry.repositoriesInside === 1 ? T.repositoryInside : format(T.repositoriesInside, entry.repositoriesInside);
            cell.appendChild(el('span', 'move-inside', ' ' + inside));
        }
        return cell;
    }

    function itemTable(entries) {
        var table = el('table', 'pure-table pure-table-horizontal move-table');
        var head = el('tr');
        [T.item, T.oldUrl, T.newUrl].forEach(function (h) { head.appendChild(el('th', null, h)); });
        table.appendChild(el('thead')).appendChild(head);
        var body = table.appendChild(el('tbody'));
        entries.forEach(function (entry) {
            var row = body.appendChild(el('tr', entry.problem ? 'move-problem' : null));
            row.appendChild(itemLabel(entry));
            row.appendChild(el('td', 'move-url', entry.oldUrl));
            row.appendChild(el('td', 'move-url', entry.newUrl));
            if (entry.problem) {
                var problem = body.appendChild(el('tr', 'move-problem-text'));
                var cell = problem.appendChild(el('td', null, entry.problem));
                cell.colSpan = 3;
            }
        });
        return table;
    }

    function nameList(entries) {
        var list = el('ul', 'move-list');
        entries.forEach(function (entry) {
            var item = list.appendChild(el('li'));
            item.appendChild(el('i', 'fa ' + (entry.kind === 'group' ? 'fa-folder-o' : 'fa-hdd-o')));
            item.appendChild(document.createTextNode(' ' + entry.name + (entry.oldUrl ? '  (' + entry.oldUrl + ')' : '')));
        });
        return list;
    }

    function showPlan(plan, items) {
        var body = openDialog(format(T.confirmTitle, plan.destination));
        var problems = plan.problems.slice();
        if (!plan.canMove) {
            var box = body.appendChild(el('div', 'summary-error'));
            box.appendChild(el('p', null, T.problems));
            if (problems.length > 0) {
                var list = box.appendChild(el('ul'));
                problems.forEach(function (p) { list.appendChild(el('li', null, p)); });
            }
        }
        if (plan.items.length > 0) {
            if (plan.canMove) { body.appendChild(el('p', 'hint', T.confirmHint)); }
            body.appendChild(itemTable(plan.items));
        }
        if (plan.movingWithTheirGroup.length > 0) {
            body.appendChild(el('p', null, T.movingWithGroup));
            body.appendChild(nameList(plan.movingWithTheirGroup));
        }
        if (plan.alreadyThere.length > 0) {
            body.appendChild(el('p', null, T.alreadyThere));
            body.appendChild(nameList(plan.alreadyThere));
        }
        if (plan.canMove) {
            var go = button(T.confirm, true, function () {
                go.disabled = true;
                cancel.disabled = true;
                dialog.querySelector('h2').textContent = T.moving;
                post(root.getAttribute('data-move-url'), items, plan.destinationId).then(function (result) {
                    if (result.isChecked && result.notMoved.length === 0) {
                        reload();
                    } else if (!result.isChecked) {
                        showPlan(result.plan, items);   // something changed since the check
                    } else {
                        showResult(result);
                    }
                }, failed);
            });
            var cancel = button(T.cancel, false, closeDialog);
            go.focus();
        } else {
            button(T.close, true, closeDialog).focus();
        }
    }

    function showResult(result) {
        var body = openDialog(result.moved.length === 0 ? T.nothingMoved : format(T.done, result.moved.length, result.plan.items.length));
        body.appendChild(el('p', 'summary-error', T.notMoved));
        body.appendChild(itemTable(result.notMoved));
        if (result.moved.length > 0) {
            body.appendChild(el('p', null, T.movedList));
            body.appendChild(nameList(result.moved));
        }
        button(T.close, true, reload).focus();
    }

    function confirmMove(items, destinationId) {
        openDialog('...');
        post(root.getAttribute('data-check-url'), items, destinationId).then(function (plan) {
            showPlan(plan, items);
        }, failed);
    }

    function pickDestination(items) {
        var body = openDialog(T.pickTitle);
        fetch(root.getAttribute('data-destinations-url'), { credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } })
            .then(function (response) {
                if (!response.ok) { throw new Error(response.status); }
                return response.json();
            })
            .then(function (data) {
                var choices = data.destinations.filter(function (d) {
                    return takes(d, items) && !(d.id && insideDragged(d.path, items)) && !allAlreadyThere(items, d.id);
                });
                body.appendChild(nameList(items.map(function (r) {
                    return { kind: kind(r), name: r.getAttribute('data-path') || r.getAttribute('data-name') };
                })));
                if (choices.length === 0) {
                    body.appendChild(el('p', 'summary-error', T.noDestinations));
                    button(T.close, true, closeDialog).focus();
                    return;
                }
                var label = body.appendChild(el('label', 'move-destination', T.destination + ' '));
                var select = label.appendChild(el('select'));
                choices.forEach(function (d) {
                    var option = select.appendChild(el('option', null, d.name));
                    option.value = d.id;
                });
                button(T['continue'], true, function () { confirmMove(items, select.value); });
                button(T.cancel, false, closeDialog);
                select.focus();
            })
            .catch(failed);
    }

    updateBar();
})();
