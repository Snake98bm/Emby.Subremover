define([], function () {
    'use strict';

    // SubFinder's settings page. The server sends the tabs, each setting's label, description, limits and when it shows
    // (GET SubFinder/Page), so this script only draws them; saving sends every setting back as text (POST SubFinder/Settings).

    function api() { return globalThis.ApiClient || window.ApiClient; }

    function getJson(path, query) { return api().getJSON(api().getUrl(path, query)); }

    function postJson(path, body) {
        return api().ajax({ type: 'POST', url: api().getUrl(path), data: JSON.stringify(body || {}), contentType: 'application/json', dataType: 'json' });
    }

    // Emby rejects with a fetch Response, an Error or a string; turn any of them into a message.
    function errorText(err) {
        if (err && typeof err.text === 'function') {
            return err.text().then(function (t) { return t || (err.status + ' ' + (err.statusText || '')); }, function () { return String(err.status || err); });
        }
        return Promise.resolve(err && err.message ? err.message : String(err));
    }

    function h(tag, attrs, children) {
        var e = document.createElement(tag);
        if (attrs) Object.keys(attrs).forEach(function (k) {
            var v = attrs[k];
            if (v == null || v === false) return;
            if (k === 'text') e.textContent = v;
            else if (k === 'class') e.className = v;
            else if (k === 'value') e.value = v;
            else if (k === 'checked') e.checked = !!v;
            else if (k.slice(0, 2) === 'on') e.addEventListener(k.slice(2), v);
            else e.setAttribute(k, v === true ? '' : v);
        });
        (children || []).forEach(function (c) { if (c != null) e.appendChild(typeof c === 'string' ? document.createTextNode(c) : c); });
        return e;
    }

    function splitList(text) {
        return (text || '').split(',').map(function (s) { return s.trim(); }).filter(function (s) { return s; });
    }

    var STATE_CLASS = { Succeeded: 'ok', Failed: 'err', Warning: 'warn', InProgress: 'busy', Unavailable: 'warn', Unknown: 'warn' };

    return function (view) {
        var page = null;        // what GET SubFinder/Page returned
        var values = {};        // setting name -> value text, as it will be saved
        var fields = {};        // setting name -> FieldDto
        var rows = {};          // setting name -> the element to show or hide
        var redraw = {};        // setting name -> function that refreshes its control from values
        var savedSecrets = [];  // secret settings that have a saved value (never sent to the page)
        var loaded = false;
        var pollTimer = null;
        // Set while the page is hidden: no status polling then, and a reply still on its way doesn't start it again.
        var hidden = false;

        function el(id) { return view.querySelector('#' + id); }

        function setSaveStatus(text) {
            el('srSaveStatus').textContent = text || '';
            el('srSaveStatusTop').textContent = text || '';
        }

        var dirty = false;

        function setValue(name, value) {
            values[name] = value;
            dirty = true;
            setSaveStatus('Unsaved changes — click Save.');
            applyConditions();
        }

        function showStatus(box, status) {
            if (!box) return;
            box.className = 'sr-status ' + (STATE_CLASS[status && status.State] || '');
            box.textContent = '';
            if (!status || !status.Text) return;
            if (status.Caption) box.appendChild(h('b', { text: status.Caption }));
            box.appendChild(document.createTextNode(status.Text));
        }

        // Fetches one of the lists (Successes, Errors) and draws it. While the answer is on its way the tab says so, and
        // an error while drawing is shown: without that, a slow or broken answer looks like an empty list.
        function loadList(status, caption, path, query, draw, couldnt) {
            showStatus(status, { Caption: caption, Text: 'Loading…', State: 'InProgress' });
            getJson(path, query).then(function (r) {
                try {
                    draw(r || {});
                } catch (e) {
                    showStatus(status, { Caption: caption, Text: 'Couldn\'t show the list: ' + (e && e.message ? e.message : String(e)), State: 'Failed' });
                }
            }, function (err) {
                errorText(err).then(function (t) { showStatus(status, { Caption: caption, Text: couldnt + t, State: 'Failed' }); });
            });
        }

        // ---------------------------------------------------------------- counts above the tabs

        var countsTimer = null;

        // The same boxes stand above the tabs on both of SubTools' pages; a click opens the list of what the number counts.
        function countTile(kind, label, value, note, cls, tabName, open) {
            var parts = [
                h('span', { class: 'sr-count-num', text: value == null ? '–' : Number(value).toLocaleString() }),
                h('span', { class: 'sr-count-label', text: label }),
                note ? h('span', { class: 'sr-count-note', text: note }) : null
            ];
            var tile = h('button', { type: 'button', class: 'sr-count' + (cls ? ' ' + cls : ''), title: 'Show the list', onclick: function () {
                if (countList && countList.kind === kind) { closeCountList(); return; }
                countList = { kind: kind, label: label, tabName: tabName, open: open };
                drawCountList();
            } }, parts);
            tile.setAttribute('data-kind', kind);
            tile.setAttribute('aria-expanded', countList && countList.kind === kind ? 'true' : 'false');
            return tile;
        }

        // The list that is open under the boxes, or null.
        var countList = null;

        function markCountTile() {
            view.querySelectorAll('button.sr-count').forEach(function (b) {
                b.setAttribute('aria-expanded', countList && countList.kind === b.getAttribute('data-kind') ? 'true' : 'false');
            });
        }

        function closeCountList() {
            countList = null;
            markCountTile();
            var box = el('srCountList');
            if (box) { box.innerHTML = ''; box.style.display = 'none'; }
        }

        function drawCountList() {
            var box = el('srCountList');
            var shown = countList;
            if (!box || !shown) return;
            markCountTile();
            box.innerHTML = '';
            box.style.display = '';
            var note = h('div', { class: 'sr-muted', role: 'status', text: 'Loading…' });
            var rows = h('div', { class: 'sr-countlist-rows' });
            var find = h('input', { type: 'text', class: 'sr-input', placeholder: 'Search', 'aria-label': 'Search this list' });
            var asked = 0;
            function load() {
                var mine = ++asked;
                getJson('SubTools/Finder/CountList', { Kind: shown.kind, Find: find.value.trim() }).then(function (r) {
                    if (countList !== shown || mine !== asked) return;
                    note.textContent = r.Note || '';
                    rows.innerHTML = '';
                    var items = r.Items || [];
                    if (!items.length) return;
                    rows.appendChild(h('table', { class: 'sr-table' }, [
                        h('tr', {}, [h('th', { text: 'File' }), h('th', { text: r.DetailTitle }), h('th', { text: r.WhenTitle })])
                    ].concat(items.map(function (i) {
                        return h('tr', {}, [
                            h('td', {}, [h('div', { class: 'sr-file', text: i.File }), h('div', { class: 'sr-folder', text: i.Folder })]),
                            h('td', { text: i.Detail || '' }),
                            h('td', { text: i.When || '' })
                        ]);
                    }))));
                }, function (err) {
                    errorText(err).then(function (t) { if (countList === shown && mine === asked) note.textContent = 'Couldn\'t load the list: ' + t; });
                });
            }
            var typing = null;
            find.addEventListener('input', function () { clearTimeout(typing); typing = setTimeout(load, 300); });
            find.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });
            box.appendChild(h('div', { class: 'sr-countlist-head' }, [
                h('strong', { text: shown.label }),
                find,
                shown.open ? h('button', { type: 'button', class: 'sr-btn', text: 'Open the ' + shown.tabName + ' tab', onclick: function () { var go = shown.open; closeCountList(); go(); } }) : null,
                h('button', { type: 'button', class: 'sr-btn', text: '✕ Close', onclick: closeCountList })
            ]));
            box.appendChild(note);
            box.appendChild(rows);
            load();
        }

        function showCounts(c) {
            var box = el('srCounts');
            if (!box || !c) return;
            box.innerHTML = '';
            var since = c.Since ? 'since ' + c.Since : null;
            var add = function (kind, label, value, note, cls, tabName, open) { box.appendChild(countTile(kind, label, value, note, cls, tabName, open)); };
            add('needed', 'Still need a subtitle', c.StillNeeded, c.StillNeededNote);
            add('found', 'Subtitles found', c.Found, null, '', 'Found', function () { showTab('Successes'); });
            add('notfound', 'Subtitles not found', c.Errors, c.Errors === 1 ? 'video' : 'videos', c.Errors > 0 ? 'err' : '', 'Not found', function () { showTab('Errors'); });
            add('timing', 'Subtitle timing fixed', c.TimingFixed, 'moved to fit the speech', '', 'Subtitle files', function () { goToolTab('SubtitleFiles'); });
            add('removed', 'Subtitles removed', c.TracksRemoved, 'from ' + Number(c.VideosRewritten || 0).toLocaleString() + (c.VideosRewritten === 1 ? ' video' : ' videos') + (since ? ', ' + since : ''), '', 'Remove subtitles', function () { goToolTab('Subtitles'); });
            add('ocr', 'Subtitles made by OCR', c.OcrFiles, since, '', 'OCR', function () { goToolTab('Ocr'); });
            add('ads', 'Subtitle ads removed', c.AdLines, since, '', 'Subtitle files', function () { goToolTab('SubtitleFiles'); });
            add('errors', 'Errors', c.VideoErrors, 'videos that failed', c.VideoErrors > 0 ? 'err' : '', 'Errors', function () { goToolTab('Errors'); });
            if (c.Problem) box.appendChild(h('div', { class: 'sr-count-note', text: c.Problem }));
        }

        // While "Still needed" is being counted, looks again every few seconds.
        function refreshCounts() {
            clearTimeout(countsTimer);
            if (hidden) return;
            getJson('SubTools/Finder/Counts').then(function (c) {
                showCounts(c);
                if (c && c.Counting && !hidden) countsTimer = setTimeout(refreshCounts, 3000);
            }, function () { });
        }

        // ---------------------------------------------------------------- tabs

        function showTab(id) {
            el('srTabs').querySelectorAll('.sr-tab').forEach(function (b) { b.setAttribute('aria-selected', b.getAttribute('data-tab') === id ? 'true' : 'false'); });
            view.querySelectorAll('.sr-panel').forEach(function (p) { p.classList.toggle('sr-active', p.getAttribute('data-panel') === id); });
            try { sessionStorage.setItem('subFinderTab', id); } catch (e) { }
            // Save sits above the tab's Help, not under it, so it is in reach after the last setting.
            var bar = view.querySelector('.sr-savebar');
            var panel = view.querySelector('.sr-panel.sr-active');
            var help = panel && panel.querySelector('.sr-helpbox');
            if (bar) {
                if (help) panel.insertBefore(bar, help);
                else el('srForm').appendChild(bar);
            }
            if (id === 'Successes') loadSuccesses();
            if (id === 'Errors') loadErrors();
            if (id === 'Order') refreshStatus();
        }

        // ---------------------------------------------------------------- settings

        function conditionMet(c) {
            if (!c) return true;
            var v = values[c.Field];
            switch (c.Is) {
                case 'IsTrue': return v === 'true';
                case 'IsFalse': return v !== 'true';
                case 'IsNotNullOrEmpty': return !!v;
                case 'IsNull': return !v;
                case 'IsEqual': return v === c.Value;
                case 'IsNotEqual': return v !== c.Value;
                default: return true;
            }
        }

        function applyConditions() {
            Object.keys(rows).forEach(function (name) {
                rows[name].style.display = conditionMet(fields[name].VisibleIf) ? '' : 'none';
            });
        }

        function choicesFor(field) {
            if (field.Options) return field.Options;
            if (field.Source === 'Libraries') return page.Libraries || [];
            if (field.Source === 'Languages') return page.Languages || [];
            return [];
        }

        function description(field) {
            return field.Description ? h('div', { class: 'sr-help', text: field.Description }) : null;
        }

        function boolControl(field) {
            var box = h('input', { type: 'checkbox', checked: values[field.Name] === 'true',
                onchange: function () { setValue(field.Name, box.checked ? 'true' : 'false'); } });
            redraw[field.Name] = function () { box.checked = values[field.Name] === 'true'; };
            return h('label', { class: 'sr-check' }, [box, h('span', {}, [
                h('strong', { text: field.Label }),
                field.Description ? h('br') : null,
                field.Description ? h('span', { class: 'sr-muted', text: field.Description }) : null
            ])]);
        }

        function selectControl(field) {
            var select = h('select', { id: 'sr_' + field.Name, onchange: function () { setValue(field.Name, select.value); } });
            function fill() {
                select.innerHTML = '';
                choicesFor(field).forEach(function (c) { select.appendChild(h('option', { value: c.Value, text: c.Name })); });
                select.value = values[field.Name] || '';
            }
            fill();
            redraw[field.Name] = fill;
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), select, description(field)]);
        }

        function multiSelectControl(field) {
            var choices = choicesFor(field);
            var long = choices.length > 20;
            var filter = long ? h('input', { type: 'text', class: 'sr-filter', placeholder: 'Type to find…', oninput: function () { draw(); } }) : null;
            var chips = h('div', { class: 'sr-chips' });
            var picked = h('div', { class: 'sr-picked sr-muted' });
            var names = {};
            choices.forEach(function (c) { names[c.Value] = c.Name; });

            function draw() {
                var selected = splitList(values[field.Name]);
                var q = filter ? filter.value.trim().toLowerCase() : '';
                chips.innerHTML = '';
                // Picked ones first, so they're easy to see in a long list. Libraries keep their order: it's the order they're done in.
                var shown = field.Source === 'Libraries' ? choices : choices.slice().sort(function (a, b) {
                    return (selected.indexOf(b.Value) >= 0) - (selected.indexOf(a.Value) >= 0);
                });
                shown.forEach(function (c) {
                    var on = selected.indexOf(c.Value) >= 0;
                    if (q && !on && c.Name.toLowerCase().indexOf(q) < 0 && c.Value.toLowerCase().indexOf(q) < 0) return;
                    var box = h('input', { type: 'checkbox', checked: on, onchange: function () {
                        var now = splitList(values[field.Name]).filter(function (v) { return v !== c.Value; });
                        if (box.checked) now.push(c.Value);
                        setValue(field.Name, now.join(','));
                        draw();
                    } });
                    chips.appendChild(h('label', { class: 'sr-chip' + (on ? ' on' : '') }, [box, c.Name]));
                });
                picked.textContent = selected.length
                    ? 'Picked: ' + selected.map(function (v) { return names[v] || v; }).join(', ')
                    : 'Nothing picked.';
            }
            draw();
            redraw[field.Name] = draw;
            return h('div', { class: 'sr-field' }, [h('span', { class: 'sr-label', text: field.Label }), filter, chips, picked, description(field)]);
        }

        // A number box as wide as its biggest value (room for the arrows), the digits on the right.
        function numberWidth(input, field) {
            var digits = String(field.Max != null ? field.Max : 99999).length;
            input.style.width = (digits + 3) + 'em';
            input.style.maxWidth = '100%';
            input.style.textAlign = 'right';
        }

        function textControl(field) {
            var input = field.Kind === 'multiline' ? h('textarea', { id: 'sr_' + field.Name, rows: field.Lines || 3 })
                : h('input', { id: 'sr_' + field.Name, type: field.Kind === 'int' ? 'number' : 'text', min: field.Min, max: field.Max, step: field.Kind === 'int' ? 1 : null });
            if (field.Kind === 'int') numberWidth(input, field);
            input.value = values[field.Name] || '';
            input.addEventListener('input', function () { setValue(field.Name, input.value); });
            redraw[field.Name] = function () { input.value = values[field.Name] || ''; };
            // A number says what a new install starts with, to the right of the box.
            var box = field.Kind === 'int' && field.Default != null
                ? h('div', { class: 'sr-with-default' }, [input, h('span', { class: 'sr-muted', text: 'default ' + Number(field.Default).toLocaleString() })])
                : input;
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), box, description(field)]);
        }

        // A password or API key: the saved one is never sent to the page, so the box is empty and only says whether one is saved.
        function secretControl(field) {
            var input = h('input', { id: 'sr_' + field.Name, type: 'password', autocomplete: 'new-password', spellcheck: 'false' });
            function fill() {
                input.value = values[field.Name] || '';
                input.placeholder = savedSecrets.indexOf(field.Name) >= 0 ? 'Saved — leave empty to keep it' : 'Not set';
            }
            fill();
            input.addEventListener('input', function () { setValue(field.Name, input.value); });
            // The eye sits inside the box and shows only once something is typed: a saved key never comes back to the page,
            // so there is nothing to show while the box is empty.
            var eye = h('button', { type: 'button', class: 'sr-eye', text: '👁', title: 'Show what you typed', 'aria-label': 'Show ' + field.Label, 'aria-pressed': 'false' });
            function setShown(show) {
                input.type = show ? 'text' : 'password';
                eye.setAttribute('aria-pressed', show ? 'true' : 'false');
                eye.title = show ? 'Hide it again' : 'Show what you typed';
                eye.setAttribute('aria-label', (show ? 'Hide ' : 'Show ') + field.Label);
            }
            function eyeVisible() {
                eye.hidden = !input.value;
                if (!input.value) setShown(false);
            }
            eye.addEventListener('click', function () { setShown(input.type === 'password'); input.focus(); });
            input.addEventListener('input', eyeVisible);
            redraw[field.Name] = function () { fill(); eyeVisible(); };
            eyeVisible();
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), h('div', { class: 'sr-secret' }, [input, eye]), description(field)]);
        }

        // The order the sources are tried in: a list with up and down buttons, saved as "own,subdl,subsource,emby".
        function orderControl(field) {
            var list = h('ol', { class: 'sr-order' });
            var names = {};
            (field.Options || []).forEach(function (o) { names[o.Value] = o.Name; });
            function current() {
                var picked = splitList(values[field.Name]).filter(function (v) { return names[v]; });
                (field.Options || []).forEach(function (o) { if (picked.indexOf(o.Value) < 0) picked.push(o.Value); });
                return picked;
            }
            function move(from, to) {
                var order = current();
                if (to < 0 || to >= order.length) return;
                var item = order.splice(from, 1)[0];
                order.splice(to, 0, item);
                setValue(field.Name, order.join(','));
                draw();
            }
            function draw() {
                list.innerHTML = '';
                var order = current();
                order.forEach(function (v, i) {
                    list.appendChild(h('li', { class: 'sr-order-item' }, [
                        h('span', { class: 'sr-order-name', text: names[v] || v }),
                        h('button', { type: 'button', class: 'sr-btn sr-small', text: '▲', title: 'Try earlier', 'aria-label': 'Move ' + (names[v] || v) + ' up', disabled: i === 0,
                            onclick: function () { move(i, i - 1); } }),
                        h('button', { type: 'button', class: 'sr-btn sr-small', text: '▼', title: 'Try later', 'aria-label': 'Move ' + (names[v] || v) + ' down', disabled: i === order.length - 1,
                            onclick: function () { move(i, i + 1); } })
                    ]));
                });
            }
            draw();
            redraw[field.Name] = draw;
            return h('div', { class: 'sr-field' }, [h('span', { class: 'sr-label', text: field.Label }), list, description(field)]);
        }

        function fieldControl(field) {
            fields[field.Name] = field;
            var node = field.Kind === 'order' ? orderControl(field)
                : field.Kind === 'bool' ? boolControl(field)
                : field.Kind === 'multiselect' ? multiSelectControl(field)
                : field.Kind === 'select' ? selectControl(field)
                : field.Kind === 'secret' ? secretControl(field)
                : textControl(field);
            // Settings that only show with another one on are set in a little.
            if (field.VisibleIf && (field.VisibleIf.Is === 'IsTrue' || field.VisibleIf.Is === 'IsEqual')) node.classList.add('sr-indent');
            rows[field.Name] = node;
            return node;
        }

        // ---------------------------------------------------------------- the page's own parts

        // Runs start and stop on SubTools' Run tab; this tab is what a run does.
        function openToolTab(id) {
            try { sessionStorage.setItem('subRemoverTab', id); } catch (e) { }
        }

        var TOOLS_PAGE = '#!/configurationpage?name=SubRemoverSettings';

        // From a box above the tabs to one of SubTools' own tabs, saving on the way like the tab links.
        function goToolTab(id) {
            openToolTab(id);
            if (!dirty) { window.location.href = TOOLS_PAGE; return; }
            save().then(function (ok) { if (ok) window.location.href = TOOLS_PAGE; });
        }

        // A link to one of SubTools' own tabs. Changes not saved yet are saved on the way there, not lost.
        function toolTabLink(id, attrs) {
            attrs.href = TOOLS_PAGE;
            attrs.onclick = function (e) {
                openToolTab(id);
                if (!dirty) return;
                e.preventDefault();
                save().then(function (ok) { if (ok) window.location.href = TOOLS_PAGE; });
            };
            return h('a', attrs);
        }

        // Find subtitles on its own: start and stop it here, with how it's going and the downloads left today. A SubTools
        // run (Run tab) does the same as its first step.
        function runNoteWidget() {
            var status = h('div', { class: 'sr-status', id: 'srRunStatus', role: 'status' });
            var quota = h('div', { class: 'sr-status', id: 'srRunQuota', role: 'status' });
            showStatus(status, page.Status);
            showStatus(quota, page.Quota);
            return h('div', { class: 'sr-card' }, [
                h('h3', { text: 'Run Find subtitles on its own' }),
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn sr-primary', id: 'srFindNow', text: '▶ Find subtitles now', onclick: findNow }),
                    h('button', { type: 'button', class: 'sr-btn', text: '■ Stop', onclick: stopFind }),
                    h('button', { type: 'button', class: 'sr-btn', id: 'srRescan', text: '🔄 Rescan media', onclick: rescanMedia,
                        title: 'Looks in every video\'s folder for the subtitles it has and updates "Still need a subtitle". Nothing is searched or downloaded.' })
                ]),
                h('div', { class: 'sr-muted' }, [
                    'Saves your settings, then goes straight to the videos Emby lists without a subtitle in your languages and downloads ' +
                    'for them, until today\'s downloads run out. The rest of the library isn\'t checked again. Rescan media only updates ' +
                    '"Still need a subtitle" by looking in every video\'s folder (slow on a big share); the next Find subtitles now uses that list too. Nothing else is done: ' +
                    'no track is removed and no video is changed. It keeps to the libraries ticked on the ',
                    toolTabLink('Run', { text: 'Run tab' }),
                    ' and to its Test mode there. Finding subtitles is also the first step of every SubTools run. Its logs are on the ',
                    toolTabLink('Logs', { text: 'Logs tab' }),
                    '.'
                ]),
                status,
                quota
            ]);
        }

        function findNow() {
            save().then(function (ok) {
                if (!ok) return;
                postJson('SubTools/Finder/Run').then(function (r) {
                    showRun(r);
                    pollIfRunning({ State: 'InProgress' });
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Status', Text: 'Couldn\'t start: ' + t, State: 'Failed' }); });
                });
            });
        }

        function rescanMedia() {
            save().then(function (ok) {
                if (!ok) return;
                postJson('SubTools/Finder/Rescan').then(function (st) {
                    showStatus(el('srRunStatus'), st);
                    refreshCounts();
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Rescan', Text: 'Couldn\'t start: ' + t, State: 'Failed' }); });
                });
            });
        }

        function stopFind() {
            postJson('SubTools/Finder/Stop').then(function (r) {
                showRun(r);
                pollIfRunning(r.Status);
            }, function (err) {
                errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Status', Text: 'Couldn\'t stop: ' + t, State: 'Failed' }); });
            });
        }

        function quotaWidget() {
            var quota = h('div', { class: 'sr-status', id: 'srOrderQuota', role: 'status' });
            showStatus(quota, page.Quota);
            return quota;
        }

        function accountWidget() {
            var box = h('div', { class: 'sr-status', id: 'srAccountStatus', role: 'status' });
            var test = h('button', { type: 'button', class: 'sr-btn', text: '🔑 Test sign-in', onclick: function () {
                save().then(function (ok) {
                    if (!ok) return;
                    test.disabled = true;
                    showStatus(box, { Caption: 'Sign-in', Text: 'Signing in…', State: 'InProgress' });
                    postJson('SubTools/Finder/Account/Test').then(function (s) {
                        test.disabled = false;
                        showStatus(box, s);
                        refreshStatus();
                    }, function (err) {
                        test.disabled = false;
                        errorText(err).then(function (t) { showStatus(box, { Caption: 'Sign-in', Text: 'Couldn\'t test the sign-in: ' + t, State: 'Failed' }); });
                    });
                });
            } });
            var forget = h('button', { type: 'button', class: 'sr-btn sr-danger', text: 'Forget the saved sign-in', onclick: function () {
                if (!window.confirm('Forget the saved API key, username and password?')) return;
                postJson('SubTools/Finder/Account/Forget').then(function (r) {
                    applySaved(r, toolValues());
                    showStatus(box, { Caption: 'Sign-in', Text: r.Message, State: 'Succeeded' });
                    refreshStatus();
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(box, { Caption: 'Sign-in', Text: 'Couldn\'t forget it: ' + t, State: 'Failed' }); });
                });
            } });
            var node = h('div', {}, [
                h('div', { class: 'sr-buttons' }, [test, forget,
                    h('span', { class: 'sr-muted', text: 'Test sign-in saves the settings, signs in and shows what\'s left today. It uses no download.' })]),
                box
            ]);
            // Shows with the account's own settings.
            fields.__account = { VisibleIf: { Field: 'UseOwnAccount', Is: 'IsTrue' } };
            rows.__account = node;
            node.classList.add('sr-indent');
            return node;
        }

        // Test key and Forget for SubDL or SubSource: shows with the source's own settings.
        function keyWidget(source, label, onField) {
            var box = h('div', { class: 'sr-status', role: 'status' });
            var test = h('button', { type: 'button', class: 'sr-btn', text: '🔑 Test key', onclick: function () {
                save().then(function (ok) {
                    if (!ok) return;
                    test.disabled = true;
                    showStatus(box, { Caption: label, Text: 'Testing…', State: 'InProgress' });
                    postJson('SubTools/Finder/Source/Test', { Source: source }).then(function (s) {
                        test.disabled = false;
                        showStatus(box, s);
                        refreshStatus();
                    }, function (err) {
                        test.disabled = false;
                        errorText(err).then(function (t) { showStatus(box, { Caption: label, Text: 'Couldn\'t test the key: ' + t, State: 'Failed' }); });
                    });
                });
            } });
            var forget = h('button', { type: 'button', class: 'sr-btn sr-danger', text: 'Forget the saved key', onclick: function () {
                if (!window.confirm('Forget the saved ' + label + ' API key?')) return;
                postJson('SubTools/Finder/Source/Forget', { Source: source }).then(function (r) {
                    applySaved(r, toolValues());
                    showStatus(box, { Caption: label, Text: r.Message, State: r.Ok ? 'Succeeded' : 'Failed' });
                    refreshStatus();
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(box, { Caption: label, Text: 'Couldn\'t forget it: ' + t, State: 'Failed' }); });
                });
            } });
            var node = h('div', {}, [
                h('div', { class: 'sr-buttons' }, [test, forget,
                    h('span', { class: 'sr-muted', text: 'Test key saves the settings and makes one search. It uses no download.' })]),
                box
            ]);
            fields['__' + source] = { VisibleIf: { Field: onField, Is: 'IsTrue' } };
            rows['__' + source] = node;
            node.classList.add('sr-indent');
            return node;
        }

        function subdlKeyWidget() { return keyWidget('subdl', 'SubDL', 'UseSubDl'); }
        function subsourceKeyWidget() { return keyWidget('subsource', 'SubSource', 'UseSubSource'); }

        // ---------------------------------------------------------------- Successes tab

        function successesWidget() {
            return h('div', {}, [
                h('h3', { text: 'Subtitles kept' }),
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadSuccesses(); } }),
                    h('span', { class: 'sr-muted', text: 'Every subtitle downloaded and kept, newest first.' })
                ]),
                h('div', { class: 'sr-status', id: 'srSuccessStatus', role: 'status' }),
                h('div', { id: 'srSuccessList' }),
                h('h3', { text: 'What\'s been kept' }),
                h('div', { class: 'sr-help', text: 'One line per subtitle kept or removed, newest first (subfinder-successes.log in the folder SubTools-logs in Emby\'s plugin configurations folder).' }),
                h('div', { class: 'sr-buttons' }, [
                    h('a', { class: 'sr-btn', id: 'srSuccessLogOpen', target: '_blank', rel: 'noopener', text: 'Open in a new window ↗' }),
                    h('a', { class: 'sr-btn', id: 'srSuccessLogDownload', text: '⬇ Download' })
                ]),
                h('textarea', { id: 'srSuccessLogText', rows: 12, readonly: true, spellcheck: 'false' })
            ]);
        }

        function loadSuccesses(after) {
            var status = el('srSuccessStatus');
            if (!el('srSuccessList')) return;
            loadList(status, 'Found', 'SubTools/Finder/Successes', undefined, function (r) {
                el('srSuccessLogText').value = r.LogText || 'Nothing yet.';
                el('srSuccessLogOpen').href = r.LogOpenUrl;
                el('srSuccessLogDownload').href = r.LogDownloadUrl;
                drawSuccesses(r);
                if (after) refreshCounts();
                if (after && after.Text) showStatus(status, after);
            }, 'Couldn\'t list the subtitles: ');
        }

        function drawSuccesses(r) {
            var list = el('srSuccessList');
            var status = el('srSuccessStatus');
            list.innerHTML = '';
            var items = r.Items || [];
            if (!items.length) {
                showStatus(status, { Caption: 'Found', Text: 'No subtitle kept yet.', State: 'None' });
                return;
            }
            showStatus(status, { Caption: 'Found', State: 'Succeeded', Text: r.Total + (r.Total === 1 ? ' subtitle' : ' subtitles') + ' kept.' +
                (r.Total > items.length ? ' The newest ' + items.length + ' are listed.' : '') + (r.Note ? ' ' + r.Note : '') });

            var boxes = [];
            var removeBtn = h('button', { type: 'button', class: 'sr-btn sr-danger', text: 'Remove and try another', disabled: true, onclick: remove });
            var all = h('input', { type: 'checkbox', title: 'Select all', onchange: function () {
                boxes.forEach(function (b) { b.checked = all.checked; });
                update();
            } });
            function update() {
                var n = boxes.filter(function (b) { return b.checked; }).length;
                removeBtn.disabled = n === 0;
                removeBtn.textContent = n > 1 ? 'Remove ' + n + ' and try others' : 'Remove and try another';
                all.checked = n > 0 && n === boxes.length;
            }
            function remove() {
                var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b._id; });
                if (!picked.length) return;
                var what = picked.length === 1 ? 'this subtitle file' : 'these ' + picked.length + ' subtitle files';
                if (!window.confirm('Delete ' + what + '? Each one is marked as bad, so it is never downloaded for its video again and the next run tries another.')) return;
                removeBtn.disabled = true;
                postJson('SubTools/Finder/Successes/Remove', { Ids: picked.join('\n') }).then(function (s) {
                    loadSuccesses(s);
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(status, { Caption: 'Found', Text: 'Couldn\'t remove: ' + t, State: 'Failed' }); });
                    update();
                });
            }

            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', {}, [all]), h('th', { text: 'Subtitle' }), h('th', { text: 'Match' }), h('th', { text: 'Kept' })])]);
            items.forEach(function (item) {
                var box = h('input', { type: 'checkbox', onchange: update });
                box._id = item.Id;
                boxes.push(box);
                table.appendChild(h('tr', {}, [
                    h('td', {}, [box]),
                    h('td', {}, [
                        h('div', { class: 'sr-file', text: item.File || item.Video }),
                        h('div', { class: 'sr-folder', text: item.Folder }),
                        item.Missing ? h('div', { class: 'sr-folder', text: 'The file is no longer there.' }) : null,
                        h('div', { class: 'sr-change', text: item.Release }),
                        h('div', { class: 'sr-change', text: (item.Shifted ? 'Moved to fit: ' : 'Timing: ') + (item.Timing || 'not recorded') }),
                        // Its own lines are kept with it, so they show after the run log is deleted; older ones only had the link.
                        item.LogLines && item.LogLines.length
                            ? h('details', { class: 'sr-change' }, [h('summary', { text: 'What the run log said' }),
                                h('pre', { class: 'sr-loglines', text: item.LogLines.join('\n') })])
                            : item.LogUrl ? h('div', { class: 'sr-change' }, [h('a', { href: item.LogUrl, target: '_blank', rel: 'noopener', text: item.LogName + ' ↗' })])
                            : null
                    ]),
                    h('td', {}, [
                        h('div', { text: (item.Language || '') + (item.Match ? ', ' + item.Match + ' match' : '') }),
                        h('div', { class: 'sr-folder', text: item.Account })
                    ]),
                    h('td', { text: item.When })
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(scroller);
            list.appendChild(h('div', { class: 'sr-buttons' }, [removeBtn,
                h('span', { class: 'sr-muted', text: 'Deletes the ticked subtitle files and blocks them, so the next run downloads a different one.' })]));
            fitRows(scroller, table, 6);
        }

        // ---------------------------------------------------------------- Errors tab

        function errorsWidget() {
            var show = h('select', { id: 'srErrorsShow', onchange: function () { loadErrors(); } }, [
                h('option', { value: 'checks', text: 'Downloads failed the checks' }),
                h('option', { value: 'save', text: 'Couldn\'t be saved' }),
                h('option', { value: 'nothing', text: 'Nothing on offer' }),
                h('option', { value: 'all', text: 'All' })
            ]);
            return h('div', {}, [
                h('h3', { text: 'Videos with no usable subtitle' }),
                h('div', { class: 'sr-buttons' }, [
                    h('label', { class: 'sr-muted', text: 'Show' }), show,
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadErrors(); } })
                ]),
                h('div', { class: 'sr-status', id: 'srErrorsStatus', role: 'status' }),
                h('div', { id: 'srErrorsList' }),
                h('h3', { text: 'What\'s been going on' }),
                h('div', { class: 'sr-help', text: 'Every rejected download, failure and retry across runs, newest first (subfinder-failures.log in the folder SubTools-logs in Emby\'s plugin configurations folder). Each line names the run log with the details.' }),
                h('div', { class: 'sr-buttons' }, [
                    h('a', { class: 'sr-btn', id: 'srFailLogOpen', target: '_blank', rel: 'noopener', text: 'Open in a new window ↗' }),
                    h('a', { class: 'sr-btn', id: 'srFailLogDownload', text: '⬇ Download' })
                ]),
                h('div', { id: 'srFailLogTable' })
            ]);
        }

        // A line is "2026-12-14 08:19:37  FORGOTTEN \\nas\Movies\X\X.mkv: the next run tries it again".
        var HISTORY_KIND = { FAILED: ['Failed', 'test'], REJECTED: ['Rejected', 'test'], NOTHING: ['Nothing on offer', 'off'], SKIPPED: ['Skipped', 'off'],
            WORKED: ['Worked', 'real'], FOUND: ['Found', 'real'], RETRY: ['Retry', 'real'], FORGOTTEN: ['Try count cleared', 'real'], RUN: ['Whole run', 'test'],
            SOURCE: ['Account', 'test'], REMOVED: ['Removed', 'off'] };

        // "What's been going on" as a table, with filters: by what happened (the tag) and by reason (the text with names
        // and numbers taken out, so the same reason for different videos counts as one).
        function historyTable(box, text) {
            box.innerHTML = '';
            var lines = (text || '').split(/\r?\n/).filter(function (l) { return l.trim(); });
            if (!lines.length) { box.appendChild(h('div', { class: 'sr-muted', text: 'Nothing yet.' })); return; }
            var rows = lines.map(function (line) {
                var m = /^(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2})(?::\d{2})?\s+([A-Z]+)\s+(.*)$/.exec(line);
                if (!m) return { line: line, code: '', reason: '' };
                var rest = m[4], path = null, said = rest;
                var cut = rest.indexOf(': ');
                if (cut > 0 && /[\\\/]/.test(rest.substring(0, cut))) { path = rest.substring(0, cut); said = rest.substring(cut + 2); }
                return { date: m[1], time: m[2], code: m[3], path: path, said: said, reason: reasonKey(said) };
            });
            // Lines that aren't entries ("… (older lines removed)" where the file was trimmed) are notes under the table,
            // not counted or offered in the filters.
            var notes = rows.filter(function (r) { return !r.code; }).map(function (r) { return r.line; });
            rows = rows.filter(function (r) { return r.code; });
            var kindPick = h('select', { class: 'sr-input', style: 'width:auto', 'aria-label': 'What happened' });
            var reasonPick = h('select', { class: 'sr-input', style: 'width:auto; max-width:40em', 'aria-label': 'Reason' });
            function fill(select, all, key, label) {
                var counts = {};
                rows.forEach(function (r) { if (r[key]) counts[r[key]] = (counts[r[key]] || 0) + 1; });
                select.innerHTML = '';
                select.appendChild(h('option', { value: '', text: all + ' (' + rows.length + ')' }));
                Object.keys(counts).sort(function (a, b) { return counts[b] - counts[a] || (a < b ? -1 : 1); }).slice(0, 60).forEach(function (k) {
                    select.appendChild(h('option', { value: k, text: label(k) + ' (' + counts[k] + ')' }));
                });
            }
            fill(kindPick, 'Everything', 'code', function (k) { return (HISTORY_KIND[k] || [k])[0]; });
            fill(reasonPick, 'Any reason', 'reason', function (k) { return k.length > 90 ? k.substring(0, 88) + '…' : k; });
            var holder = h('div');
            var note = h('div', { class: 'sr-muted' });
            function draw() {
                var max = 300;
                var shown = rows.filter(function (r) {
                    return (!kindPick.value || r.code === kindPick.value) && (!reasonPick.value || r.reason === reasonPick.value);
                });
                var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', { text: 'When' }), h('th', { text: 'What' }), h('th', { text: 'Video' })])]);
                shown.slice(0, max).forEach(function (r) {
                    var kind = HISTORY_KIND[r.code] || [r.code.charAt(0) + r.code.slice(1).toLowerCase(), 'off'];
                    var slash = r.path ? Math.max(r.path.lastIndexOf('\\'), r.path.lastIndexOf('/')) : -1;
                    table.appendChild(h('tr', {}, [
                        h('td', { style: 'white-space: nowrap' }, [h('div', { text: r.time }), h('div', { class: 'sr-folder', text: r.date })]),
                        h('td', {}, [h('span', { class: 'sr-mode sr-mode-' + kind[1], text: kind[0].toUpperCase() })]),
                        h('td', {}, [
                            r.path ? h('div', { class: 'sr-file', text: r.path.substring(slash + 1) }) : null,
                            r.path ? h('div', { class: 'sr-folder', text: r.path.substring(0, slash) }) : null,
                            h('div', { class: 'sr-change', text: r.said })
                        ])
                    ]));
                });
                holder.innerHTML = '';
                holder.appendChild(shown.length ? h('div', { class: 'sr-scroll', style: 'max-height: 40em; overflow-y: auto' }, [table])
                    : h('div', { class: 'sr-muted', text: 'Nothing matches.' }));
                note.textContent = shown.length > max ? 'Showing the newest ' + max + ' of ' + shown.length + ' lines. Open or download the log for the rest.'
                    : (kindPick.value || reasonPick.value ? shown.length + ' of ' + rows.length + ' lines.' : '');
                if (notes.length) note.textContent = (note.textContent ? note.textContent + ' ' : '') + notes.join(' ');
            }
            kindPick.onchange = draw;
            reasonPick.onchange = draw;
            draw();
            box.appendChild(h('div', { class: 'sr-card' }, [
                h('div', { class: 'sr-buttons', style: 'margin-top:0' }, [h('span', { text: 'Show' }), kindPick, h('span', { text: 'because of' }), reasonPick]),
                holder, note]));
        }

        // A reason without the names, numbers and file names in it, so one reason for many videos is one choice.
        function reasonKey(said) {
            return (said || '')
                .replace(/\[[^\]]*\]\s*$/, '')
                .replace(/^[^\s:"]{6,}:\s/, '')       // a release name ("The.Movie.2015.1080p-GROUP: ...")
                .replace(/'[^']*'/g, "'…'")
                .replace(/"[^"]*"/g, '"…"')
                .replace(/[A-Za-z]:\\[^\s,;)]*|\\\\[^\s,;)]*|\/[^\s,;)]*\//g, '…')
                .replace(/[+-]?\d+([.,:]\d+)*/g, '#')
                .replace(/\s+/g, ' ').trim();
        }

        // after: a status to show once the list is drawn again (what Retry said), instead of the list's own summary.
        function loadErrors(after) {
            var status = el('srErrorsStatus');
            if (!el('srErrorsList')) return;
            loadList(status, 'Not found', 'SubTools/Finder/Failures', { Show: el('srErrorsShow').value }, function (r) {
                historyTable(el('srFailLogTable'), r.LogText);
                el('srFailLogOpen').href = r.LogOpenUrl;
                el('srFailLogDownload').href = r.LogDownloadUrl;
                var show = el('srErrorsShow');
                var notSaved = r.NotSaved || 0;
                show.options[0].textContent = 'Downloads failed the checks (' + r.Checks + ')';
                show.options[1].textContent = 'Couldn\'t be saved (' + notSaved + ')';
                show.options[2].textContent = 'Nothing on offer (' + r.Nothing + ')';
                show.options[3].textContent = 'All (' + (r.Checks + notSaved + r.Nothing) + ')';
                drawErrors(r);
                if (after) refreshCounts();
                if (after && after.Text) showStatus(status, after);
            }, 'Couldn\'t list the videos: ');
        }

        function drawErrors(r) {
            var list = el('srErrorsList');
            var status = el('srErrorsStatus');
            list.innerHTML = '';
            var items = r.Items || [];
            if (!items.length) {
                showStatus(status, { Caption: 'Not found', Text: 'Nothing on this list.', State: 'Succeeded' });
                return;
            }
            var skipped = items.filter(function (x) { return x.Skipped; }).length;
            showStatus(status, { Caption: 'Not found', State: skipped ? 'Warning' : 'None', Text:
                r.Total + (r.Total === 1 ? ' video' : ' videos') + ' on this list' +
                (r.Total > items.length ? ' (the newest ' + items.length + ' shown)' : '') +
                (skipped ? '; ' + skipped + (skipped === 1 ? ' is' : ' are') + ' skipped by runs now (failed ' + r.MaxRuns + ' runs in a row).' : '.') });

            var boxes = [];
            var retryBtn = h('button', { type: 'button', class: 'sr-btn sr-primary', text: '↻ Retry now', disabled: true, onclick: function () { retry(true); } });
            var laterBtn = h('button', { type: 'button', class: 'sr-btn', text: '✕ Clear try count', title: 'Forget the failed runs of the ticked videos: the next run tries them again', disabled: true, onclick: function () { retry(false); } });
            var all = h('input', { type: 'checkbox', title: 'Select all', onchange: function () {
                boxes.forEach(function (b) { b.checked = all.checked; });
                update();
            } });
            function update() {
                var n = boxes.filter(function (b) { return b.checked; }).length;
                retryBtn.disabled = laterBtn.disabled = n === 0;
                retryBtn.textContent = n > 1 ? '↻ Retry ' + n + ' now' : '↻ Retry now';
                all.checked = n > 0 && n === boxes.length;
            }
            function retry(now) {
                var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b._path; });
                if (!picked.length) return;
                retryBtn.disabled = laterBtn.disabled = true;
                postJson('SubTools/Finder/Failures/Retry', { Paths: picked.join('\n'), Now: now }).then(function (s) {
                    loadErrors(s);
                    if (now) pollIfRunning({ State: 'InProgress' });
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(status, { Caption: 'Not found', Text: 'Retry failed: ' + t, State: 'Failed' }); });
                    update();
                });
            }

            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', {}, [all]), h('th', { text: 'Video' }), h('th', { text: 'Tried' }), h('th', { text: 'Last tried' })])]);
            items.forEach(function (item) {
                var box = h('input', { type: 'checkbox', onchange: update });
                box._path = item.Path;
                boxes.push(box);
                var attempts = h('details', {}, [h('summary', { class: 'sr-folder', text: 'Every attempt (' + item.Attempts.length + ')' })]
                    .concat(item.Attempts.map(function (a) {
                        return h('div', { class: 'sr-change' }, [
                            h('b', { text: a.When + ': ' }), a.Reason || '',
                            a.LogUrl ? ' ' : null,
                            a.LogUrl ? h('a', { href: a.LogUrl, target: '_blank', rel: 'noopener', text: a.LogName + ' ↗' }) : (a.LogName ? ' (run log deleted)' : null)
                        ]);
                    })));
                table.appendChild(h('tr', {}, [
                    h('td', {}, [box]),
                    h('td', {}, [
                        h('div', { class: 'sr-file', text: item.File }),
                        h('div', { class: 'sr-folder', text: item.Folder }),
                        // Long reasons (every download that failed) show three lines; a click shows the rest.
                        h('div', { class: 'sr-change sr-clamp', title: 'Click to show all of it', text: item.LastReason || '',
                            onclick: function () { this.classList.toggle('sr-open'); } }),
                        attempts
                    ]),
                    h('td', {}, [
                        // A subtitle that couldn't have been saved was never downloaded: that isn't a failed run.
                        item.Kind !== 'nothing' && item.Count === 0 ? null
                            : h('div', { text: item.Count + (item.Count === 1 ? ' run' : ' runs') + (item.Kind !== 'nothing' && r.MaxRuns > 0 ? ' of ' + r.MaxRuns : '') }),
                        item.Skipped ? h('div', { class: 'sr-folder', text: 'Skipped by runs now' }) : null,
                        item.TriedAgain ? h('div', { class: 'sr-folder', text: item.TriedAgain }) : null
                    ]),
                    h('td', { text: item.LastFailed })
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(scroller);
            list.appendChild(h('div', { class: 'sr-buttons' }, [retryBtn, laterBtn,
                h('span', { class: 'sr-muted', text: 'Retry now runs just these, within today\'s downloads. Clear try count forgets their failed runs, so the next run tries them again.' })]));
            fitRows(scroller, table, 6);
        }

        // A long list scrolls in a box as high as its first rows (as the Backups tab's clean-up list does), with the
        // header and the buttons under it in reach, so the page stays short.
        function fitRows(scroller, table, rows) {
            if (table.rows.length <= rows + 1) return;   // rows[0] is the header
            var last = table.rows[rows];
            // Never taller than 22em, so tall rows (long reasons) still scroll in a short box like the Errors list.
            // Drawn while its tab is hidden, rows have no height yet: the 22em alone.
            scroller.style.maxHeight = last.offsetHeight ? 'min(' + (last.offsetTop + last.offsetHeight + 2) + 'px, 22em)' : '22em';
            scroller.style.overflowY = 'auto';
        }

        // ---------------------------------------------------------------- Hash-matched tab (SubTools' own settings)

        function hashWidget() {
            var box = h('div', { class: 'sr-status', id: 'srHashStatus', role: 'status' });
            showStatus(box, toolPage && toolPage.HashStatus);
            function start(countOnly) {
                save().then(function (ok) {
                    if (!ok) return;
                    var over = el('srHashStartOver');
                    postJson('SubRemover/HashSubtitles', { CountOnly: countOnly, StartOver: !!(over && over.checked) }).then(function (s) {
                        if (over) over.checked = false;
                        showStatus(el('srHashStatus'), s);
                        pollHash({ State: 'InProgress' });
                    }, function (err) {
                        errorText(err).then(function (t) { showStatus(el('srHashStatus'), { Caption: 'Hash-matched subtitles', Text: 'Could not start: ' + t, State: 'Failed' }); });
                    });
                });
            }
            return h('div', {}, [
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '🔍 Count hash-matched subtitles', onclick: function () { start(true); } }),
                    h('button', { type: 'button', class: 'sr-btn', text: '⬇ Download hash-matched subtitles', onclick: function () { start(false); } })
                ]),
                h('label', { class: 'sr-check' }, [h('input', { type: 'checkbox', id: 'srHashStartOver' }),
                    h('span', { text: 'Start over (otherwise a stopped Count or Download carries on where it got to)' })]),
                h('div', { class: 'sr-muted', text: 'Goes through your libraries without changing any video. Count only asks the downloaders and downloads nothing. Run Download before SubRemover or AudioRemover change your videos.' }),
                box
            ]);
        }

        var hashTimer;
        function pollHash(status) {
            clearTimeout(hashTimer);
            if (hidden || !status || status.State !== 'InProgress') return;
            hashTimer = setTimeout(function () {
                getJson('SubRemover/HashSubtitles/Status').then(function (s) {
                    var box = el('srHashStatus');
                    if (box) showStatus(box, s);
                    pollHash(s);
                }, function () { pollHash(status); });
            }, 4000);
        }

        var WIDGETS = { hashSubs: hashWidget, runNote: runNoteWidget, account: accountWidget, subdlKey: subdlKeyWidget, subsourceKey: subsourceKeyWidget, quota: quotaWidget, successes: successesWidget, errors: errorsWidget, };

        // ---------------------------------------------------------------- draw

        function draw() {
            // The same heading as SubTools' page: this is its Find subtitles tab.
            el('srTitle').textContent = (toolPage && toolPage.Title) || 'SubTools';
            el('srLead').textContent = (toolPage && toolPage.Description) || '';
            el('srFindLead').textContent = page.Description;
            var tabs = el('srTabs');
            var panels = el('srPanels');
            tabs.innerHTML = '';
            // The Save bar may sit inside a panel (above its Help): put it back before the panels are drawn again.
            var savebar = view.querySelector('.sr-savebar');
            if (savebar) el('srForm').appendChild(savebar);
            panels.innerHTML = '';
            fields = {}; rows = {}; redraw = {};

            page.Tabs.forEach(function (tab) {
                tabs.appendChild(h('button', { type: 'button', class: 'sr-tab', role: 'tab', 'data-tab': tab.Id, text: tab.Name,
                    onclick: function () { showTab(tab.Id); } }));
                var panel = h('section', { class: 'sr-panel', 'data-panel': tab.Id });
                tab.Entries.forEach(function (e) {
                    if (e.Kind === 'heading') panel.appendChild(h('h3', { text: e.Text }));
                    else if (e.Kind === 'field') panel.appendChild(fieldControl(e.Field));
                    else if (WIDGETS[e.Text]) panel.appendChild(WIDGETS[e.Text]());
                });
                if (tab.Help && tab.Help.length) {
                    var dl = h('dl');
                    tab.Help.forEach(function (x) { dl.appendChild(h('dt', { text: x.Setting })); dl.appendChild(h('dd', { text: x.Text })); });
                    panel.appendChild(h('div', { class: 'sr-helpbox' }, [h('h3', { text: 'Help' }), dl]));
                }
                panels.appendChild(panel);
            });
            applyConditions();

            var first = page.Tabs[0].Id;
            var start = first;
            try { start = sessionStorage.getItem('subFinderTab') || first; } catch (e) { }
            if (!page.Tabs.some(function (t) { return t.Id === start; })) start = first;
            showTab(start);
        }

        // ---------------------------------------------------------------- load / save / run

        // SubTools' own tabs, so this page reads as SubTools' "Find subtitles" tab. A click there opens SubTools' page on
        // that tab (its page starts on the tab kept under subRemoverTab).
        function drawToolTabs(toolTabs) {
            var row = el('srToolTabs');
            row.innerHTML = '';
            var here = h('span', { class: 'sr-tab', role: 'tab', 'aria-selected': 'true', text: 'Find subtitles' });
            // The same place as on SubTools' page: right after Run, before Remove subtitles (step 1 of a run comes first).
            toolTabs.forEach(function (t) {
                row.appendChild(toolTabLink(t.Id, { class: 'sr-tab', role: 'tab', 'aria-selected': 'false', text: t.Name }));
                if (t.Id === 'Run') row.appendChild(here);
            });
            if (!here.parentNode) row.appendChild(here);
        }

        var TOOL_TABS = [{ Id: 'Run', Name: 'Run' }, { Id: 'Subtitles', Name: 'Remove subtitles' }, { Id: 'SubtitleFiles', Name: 'Subtitle files' }, { Id: 'Ocr', Name: 'OCR' },
            { Id: 'Updates', Name: 'Updates' }, { Id: 'Backups', Name: 'Backups' }, { Id: 'Errors', Name: 'Errors' }, { Id: 'Logs', Name: 'Logs' }];

        // SubTools' settings shown here (the Hash-matched tab): their names, values and status come from SubTools' page.
        var toolPage = null;
        var toolFieldNames = [];

        function toolValues() {
            var v = {};
            toolFieldNames.forEach(function (n) { if (values[n] !== undefined) v[n] = values[n]; });
            return v;
        }

        function load() {
            el('srLoadError').textContent = '';
            drawToolTabs(TOOL_TABS);
            var tools = getJson('SubRemover/Page').then(function (p) { return p; }, function () { return null; });
            var mine = getJson('SubTools/Finder/Page');
            Promise.all([mine, tools]).then(function (r) {
                var p = r[0];
                toolPage = r[1];
                // Another SubTools DLL (or the old SubFinder) in the plugins folder: said at the top, with where it is.
                if (el('srBanner')) el('srBanner').textContent = (toolPage && toolPage.Banner) || '';
                toolFieldNames = [];
                if (toolPage && toolPage.Tabs) {
                    drawToolTabs(toolPage.Tabs.filter(function (t) { return !t.OnFinderPage; }).map(function (t) { return { Id: t.Id, Name: t.Name }; }));
                    // SubTools' tabs that belong here go in before Successes.
                    var at = p.Tabs.map(function (t) { return t.Id; }).indexOf('Successes');
                    if (at < 0) at = p.Tabs.length;
                    toolPage.Tabs.filter(function (t) { return t.OnFinderPage; }).forEach(function (t) {
                        p.Tabs.splice(at++, 0, t);
                        t.Entries.forEach(function (e) { if (e.Kind === 'field') toolFieldNames.push(e.Field.Name); });
                    });
                }
                page = p;
                values = Object.assign({}, p.Values);
                toolFieldNames.forEach(function (n) { values[n] = toolPage.Values[n]; });
                savedSecrets = p.SavedSecrets || [];
                loaded = true;
                dirty = false;
                draw();
                refreshCounts();
                setSaveStatus('');
                pollIfRunning(p.Status);
                if (toolPage) pollHash(toolPage.HashStatus);
            }, function (err) {
                errorText(err).then(function (t) { el('srLoadError').textContent = 'Couldn\'t load the settings: ' + t; });
            });
        }

        // What a save sent back: the values as saved, with the secret boxes emptied again.
        function applySaved(r, tools) {
            values = Object.assign({}, r.Values, tools || {});
            savedSecrets = r.SavedSecrets || [];
            Object.keys(redraw).forEach(function (k) { redraw[k](); });
            applyConditions();
            dirty = false;
        }

        function save() {
            if (!loaded) return Promise.resolve(false);
            setSaveStatus('Saving…');
            var tools = toolValues();
            // SubTools' own settings on this page (Hash-matched) are saved to SubTools first; only what's shown here.
            var first = toolFieldNames.length
                ? postJson('SubRemover/Settings', { Json: JSON.stringify(tools) }).then(function (r) {
                    if (!r.Ok) { setSaveStatus(r.Message); return null; }
                    var kept = {};
                    toolFieldNames.forEach(function (n) { if (r.Values && r.Values[n] !== undefined) kept[n] = r.Values[n]; });
                    return kept;
                })
                : Promise.resolve({});
            return first.then(function (kept) {
                if (kept === null) return false;
                return postJson('SubTools/Finder/Settings', { Json: JSON.stringify(values) }).then(function (r) {
                    if (!r.Ok) {
                        setSaveStatus(r.Message);
                        return false;
                    }
                    applySaved(r, kept);
                    setSaveStatus('Saved.');
                    refreshStatus();
                    refreshCounts();
                    return true;
                });
            }).then(null, function (err) {
                return errorText(err).then(function (t) { setSaveStatus('Not saved: ' + t); return false; });
            });
        }

        function showRun(r) {
            if (!r) return;
            showStatus(el('srRunStatus'), r.Status);
            showStatus(el('srRunQuota'), r.Quota);
            showStatus(el('srOrderQuota'), r.Quota);
        }

        function refreshStatus() {
            if (!loaded) return;
            getJson('SubTools/Finder/Status').then(showRun, function () { });
        }

        function pollIfRunning(status) {
            clearTimeout(pollTimer);
            if (hidden || !status || (status.State !== 'InProgress' && status.Text !== 'Stopping…')) return;
            pollTimer = setTimeout(function () {
                getJson('SubTools/Finder/Status').then(function (r) {
                    showRun(r);
                    // Found and Errors follow the run as it goes; Still needed is counted again once it has ended.
                    refreshCounts();
                    pollIfRunning(r.Status);
                }, function () { pollIfRunning(status); });
            }, 4000);
        }

        // The server only gives a log to a signed-in admin, and a new window has no login: the page fetches it and shows
        // or saves what came. Every link to a log goes through here.
        view.addEventListener('click', function (e) {
            var link = e.target && e.target.closest ? e.target.closest('a[href]') : null;
            var parts = link && /^(SubRemover\/Log|SubTools\/Finder\/Log)\?Name=([^&]*)(&Download=true)?$/.exec(link.getAttribute('href') || '');
            if (!parts) return;
            e.preventDefault();
            e.stopPropagation();
            var name = decodeURIComponent(parts[2]);
            var download = !!parts[3];
            // Opened now, while the click still counts: a window opened after the answer would be blocked.
            var win = download ? null : window.open('about:blank', '_blank');
            if (win) win.opener = null;
            api().ajax({ type: 'GET', url: api().getUrl(parts[1], { Name: name }), dataType: 'text' }).then(function (r) {
                return r && typeof r.text === 'function' ? r.text() : r;
            }).then(function (text) {
                var url = URL.createObjectURL(new Blob([text || ''], { type: 'text/plain;charset=utf-8' }));
                if (win) win.location.replace(url);
                else {
                    var save = h('a', { href: url, download: name });
                    document.body.appendChild(save);
                    save.click();
                    document.body.removeChild(save);
                }
                setTimeout(function () { URL.revokeObjectURL(url); }, 10 * 60 * 1000);
            }).catch(function (err) {
                if (win) win.close();
                errorText(err).then(function (t) { window.alert('Couldn\'t open the log ' + name + ': ' + t); });
            });
        });

        el('srForm').addEventListener('submit', function (e) { e.preventDefault(); save(); return false; });
        el('srSaveTop').addEventListener('click', function () { save(); });

        view.addEventListener('viewshow', function () { hidden = false; load(); });
        view.addEventListener('viewhide', function () {
            hidden = true;
            clearTimeout(pollTimer);
            clearTimeout(hashTimer);
            clearTimeout(countsTimer);
        });
    };
});
