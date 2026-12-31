define([], function () {
    'use strict';

    // SubRemover's settings page. The server sends the tabs, each setting's label, description, limits and when it shows
    // (GET SubRemover/Page), so this script only draws them; saving sends every setting back as text (POST SubRemover/Settings).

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

    var FINDER_PAGE = '#!/configurationpage?name=SubToolsFinderSettings';

    // The run's steps (Run tab): the tab each one's settings are on, and what the step line says about it.
    var STEP_TAB = {
        RunFindSubtitles: { Id: 'Find', Name: 'Find subtitles' },
        RunRemoveTracks: { Id: 'Subtitles', Name: 'Remove subtitles' },
        OcrPictureSubtitles: { Id: 'Ocr', Name: 'OCR' },
        RemoveSubtitleAds: { Id: 'SubtitleFiles', Name: 'Subtitle files' },
        FixSubtitleTiming: { Id: 'SubtitleFiles', Name: 'Subtitle files' }
    };
    var STEP_NOTE = {
        RunFindSubtitles: 'Downloads a matching, checked subtitle for videos that have none, within the daily download limit.',
        RunRemoveTracks: 'Takes out the subtitle tracks you don\'t keep. Off: no video is rewritten.',
        OcrPictureSubtitles: 'Turns picture subtitles (PGS/DVD) into text files. A last resort: only where step 1 found nothing.',
        RemoveSubtitleAds: 'Takes ad lines out of the subtitle files next to your videos, also the ones step 1 just downloaded.',
        FixSubtitleTiming: 'Measures each subtitle file against the video\'s speech and shifts the ones that are off.'
    };

    // What a step that works for real does, for its line on the Run tab.
    var STEP_REAL = {
        RunFindSubtitles: 'downloads subtitles',
        RunRemoveTracks: 'rewrites videos',
        OcrPictureSubtitles: 'writes subtitle files',
        RemoveSubtitleAds: 'changes subtitle files',
        FixSubtitleTiming: 'changes subtitle files'
    };
    var STEP_ORDER = ['RunFindSubtitles', 'RunRemoveTracks', 'OcrPictureSubtitles', 'RemoveSubtitleAds', 'FixSubtitleTiming'];

    return function (view) {
        var page = null;        // what GET SubRemover/Page returned
        var values = {};        // setting name -> value text, as it will be saved
        var fields = {};        // setting name -> FieldDto
        var rows = {};          // setting name -> the element to show or hide
        var redraw = {};        // setting name -> function that refreshes its control from values
        var modeRedraw = [];    // functions that refresh what says which steps only test (step tags, the line by Run now)
        var loaded = false;
        var dirty = false;
        var pollTimer = null;
        var findTimer = null;
        // Set while the page is hidden: no status polling then, and a reply still on its way doesn't start it again.
        var hidden = false;
        var recheckTouched = false;   // 'Re-check every video' was changed here since the page's values came
        var backupList = null;  // what GET SubRemover/Backups returned, while the restore list is open

        function el(id) { return view.querySelector('#' + id); }

        function setSaveStatus(text) {
            el('srSaveStatus').textContent = text || '';
            el('srSaveStatusTop').textContent = text || '';
        }

        function markDirty() {
            dirty = true;
            setSaveStatus('Unsaved changes — click Save.');
        }

        // The Find subtitles tab is a page of its own: changes not saved yet are saved on the way there, not lost.
        function leaveFor(href) {
            return function (e) {
                if (!dirty) return;
                e.preventDefault();
                save().then(function (ok) { if (ok) window.location.href = href; });
            };
        }

        // A setting can show twice (a step on the Run tab, and on the tab with its details): every control of it is told.
        function onRedraw(name, fn) {
            var before = redraw[name];
            redraw[name] = before ? function () { before(); fn(); } : fn;
        }

        function setValue(name, value) {
            values[name] = value;
            if (name === 'ReprocessAll') recheckTouched = true;
            markDirty();
            applyConditions();
            if (STEP_TAB[name] && redraw[name]) redraw[name]();
            if (name === 'KeepLanguages') {
                ['DefaultLanguage', 'DefaultLanguageFallback1', 'DefaultLanguageFallback2'].forEach(function (n) { if (redraw[n]) redraw[n](); });
            }
        }

        function showStatus(box, status) {
            box.className = 'sr-status ' + (STATE_CLASS[status && status.State] || '');
            box.textContent = '';
            if (!status || !status.Text) return;
            if (status.Caption) box.appendChild(h('b', { text: status.Caption }));
            box.appendChild(document.createTextNode(status.Text));
        }

        // ---------------------------------------------------------------- tabs

        function showTab(id) {
            view.querySelectorAll('.sr-tab').forEach(function (b) { b.setAttribute('aria-selected', b.getAttribute('data-tab') === id ? 'true' : 'false'); });
            view.querySelectorAll('.sr-panel').forEach(function (p) { p.classList.toggle('sr-active', p.getAttribute('data-panel') === id); });
            try { sessionStorage.setItem('subRemoverTab', id); } catch (e) { }
            // Save sits above the tab's Help, not under it, so it is in reach after the last setting.
            var bar = view.querySelector('.sr-savebar');
            var panel = view.querySelector('.sr-panel.sr-active');
            var help = panel && panel.querySelector('.sr-helpbox');
            if (bar) {
                if (help) panel.insertBefore(bar, help);
                else if (el('srForm')) el('srForm').appendChild(bar);
            }
            if (id === 'Logs') loadLog(null);
            if (id === 'Backups') loadReasons();
            if (id === 'Errors') loadErrors();
            if (id === 'SubtitleFiles') { loadBuiltIn(); loadBetter(); }
        }

        // ---------------------------------------------------------------- counts above the tabs

        var countsTimer = null;

        function goFinderTab(id) {
            try { sessionStorage.setItem('subFinderTab', id); } catch (e) { }
            if (!dirty) { window.location.href = FINDER_PAGE; return; }
            save().then(function (ok) { if (ok) window.location.href = FINDER_PAGE; });
        }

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
            add('found', 'Subtitles found', c.Found, null, '', 'Found', function () { goFinderTab('Successes'); });
            add('notfound', 'Subtitles not found', c.Errors, c.Errors === 1 ? 'video' : 'videos', c.Errors > 0 ? 'err' : '', 'Not found', function () { goFinderTab('Errors'); });
            add('timing', 'Subtitle timing fixed', c.TimingFixed, 'moved to fit the speech', '', 'Subtitle files', function () { showTab('SubtitleFiles'); });
            add('removed', 'Subtitles removed', c.TracksRemoved, 'from ' + Number(c.VideosRewritten || 0).toLocaleString() + (c.VideosRewritten === 1 ? ' video' : ' videos') + (since ? ', ' + since : ''), '', 'Remove subtitles', function () { showTab('Subtitles'); });
            add('ocr', 'Subtitles made by OCR', c.OcrFiles, since, '', 'OCR', function () { showTab('Ocr'); });
            add('ads', 'Subtitle ads removed', c.AdLines, since, '', 'Subtitle files', function () { showTab('SubtitleFiles'); });
            add('errors', 'Errors', c.VideoErrors, 'videos that failed', c.VideoErrors > 0 ? 'err' : '', 'Errors', function () { showTab('Errors'); });
            if (c.Problem) box.appendChild(h('div', { class: 'sr-count-note', text: c.Problem }));
        }

        // While "Still need a subtitle" is being counted, looks again every few seconds.
        function refreshCounts() {
            clearTimeout(countsTimer);
            if (hidden) return;
            getJson('SubTools/Finder/Counts').then(function (c) {
                showCounts(c);
                if (c && c.Counting && !hidden) countsTimer = setTimeout(refreshCounts, 3000);
            }, function () { });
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
            // Any box may change which steps only test: every step's tag and the line by Run now are brought up to date.
            modeRedraw.forEach(function (fn) { fn(); });
        }

        // What a step does as the boxes stand now: 'off', 'test' or 'real'. There are three Test modes and none touches
        // another's steps: one for step 1, one for step 2, one for steps 3 to 5, whose exception lets steps 4 and 5 work for
        // real. StepModes.cs says the same at the top of the run's log.
        function stepMode(name) {
            if (values[name] !== 'true') return 'off';
            if (name === 'RunFindSubtitles') return values.FindTestMode === 'true' ? 'test' : 'real';
            if (name === 'RunRemoveTracks') return values.RemoveTracksTestMode === 'true' ? 'test' : 'real';
            var test = values.DryRun === 'true';
            if (name === 'RemoveSubtitleAds' || name === 'FixSubtitleTiming') test = test && values.SubtitleFilesInTestMode !== 'true';
            return test ? 'test' : 'real';
        }

        // Which Test mode box decides a step.
        function testModeFor(name) {
            return name === 'RunFindSubtitles' ? 'Test mode for step 1' : name === 'RunRemoveTracks' ? 'Test mode for step 2' : 'Test mode for steps 3 to 5';
        }

        // The tag after a step's name: TEST ONLY, FOR REAL or OFF, and which Test mode box decides it.
        function stepTag(name) {
            var tag = h('span', { class: 'sr-mode' });
            var note = h('span', { class: 'sr-modenote' });
            var first = name === 'RunFindSubtitles';
            function update() {
                var mode = stepMode(name);
                tag.className = 'sr-mode sr-mode-' + mode;
                tag.textContent = mode === 'test' ? 'TEST ONLY' : mode === 'real' ? 'FOR REAL' : 'OFF';
                var which = testModeFor(name);
                var excepted = (name === 'RemoveSubtitleAds' || name === 'FixSubtitleTiming') && values.DryRun === 'true';
                if (mode === 'off') note.textContent = 'skipped';
                else if (mode === 'test') {
                    note.textContent = (first ? 'downloads nothing' : 'changes nothing') + ', the log says what it would do (' + which + ' is on)';
                    if (name === 'RunRemoveTracks' && values.DownloadHashMatchedSubtitles === 'true'
                        && (values.DryRun !== 'true' || values.SubtitleFilesInTestMode === 'true'))
                        note.textContent += '; hash-matched subtitles still download';
                } else {
                    note.textContent = STEP_REAL[name] + (excepted ? ' (the subtitle files exception is on)' : ' (' + which + ' is off)');
                }
            }
            modeRedraw.push(update);
            update();
            return h('span', { class: 'sr-modebox' }, [tag, note]);
        }

        // By Run now: what a run started this moment would only test and what it would really do.
        function runModes() {
            var line = h('div', { class: 'sr-runmodes' });
            function steps(list) {
                var text = list.length === 1 ? 'Step ' + list[0] : 'Steps ' + list.slice(0, -1).join(', ') + ' and ' + list[list.length - 1];
                return text;
            }
            function update() {
                var test = [], real = [];
                STEP_ORDER.forEach(function (name, i) {
                    var mode = stepMode(name);
                    if (mode === 'test') test.push(i + 1); else if (mode === 'real') real.push(i + 1);
                });
                line.textContent = '';
                if (!test.length && !real.length) {
                    line.className = 'sr-runmodes';
                    line.appendChild(document.createTextNode('No step is ticked: a run does nothing.'));
                    return;
                }
                line.className = 'sr-runmodes ' + (real.length ? test.length ? 'mixed' : 'real' : 'test');
                if (test.length) {
                    line.appendChild(h('span', { class: 'sr-mode sr-mode-test', text: 'TEST ONLY' }));
                    line.appendChild(document.createTextNode(' ' + steps(test) + (test.length === 1 ? ' changes' : ' change') + ' nothing. '));
                }
                if (real.length) {
                    line.appendChild(h('span', { class: 'sr-mode sr-mode-real', text: 'FOR REAL' }));
                    line.appendChild(document.createTextNode(' ' + steps(real) + (real.length === 1 ? ' downloads or changes' : ' download or change') + ' files.'));
                }
            }
            modeRedraw.push(update);
            update();
            return line;
        }

        function choicesFor(field) {
            if (field.Source === 'DefaultLanguage' && field.Name !== 'DefaultLanguage') {
                // A fallback: "None" instead of "Automatic".
                return [{ Value: '', Name: 'None' }].concat(choicesFor({ Source: 'DefaultLanguage', Name: 'DefaultLanguage' }).slice(1));
            }
            if (field.Options) return field.Options;
            if (field.Source === 'Libraries') return page.Libraries || [];
            if (field.Source === 'Languages') return page.Languages || [];
            if (field.Source === 'DefaultLanguage') {
                // Only the kept languages: the default can't go to a subtitle that gets removed.
                var names = {};
                (page.Languages || []).forEach(function (l) { names[l.Value] = l.Name; });
                var kept = splitList(values.KeepLanguages).filter(function (c) { return c !== 'und'; })
                    .map(function (c) { return { Value: c, Name: names[c] || c }; })
                    .sort(function (a, b) { return a.Name.localeCompare(b.Name); });
                return [{ Value: '', Name: 'Automatic' }].concat(kept);
            }
            return [];
        }

        function description(field) {
            return field.Description ? h('div', { class: 'sr-help', text: field.Description }) : null;
        }

        function boolControl(field) {
            var box = h('input', { type: 'checkbox', checked: values[field.Name] === 'true',
                onchange: function () { setValue(field.Name, box.checked ? 'true' : 'false'); } });
            onRedraw(field.Name, function () { box.checked = values[field.Name] === 'true'; });
            return h('label', { class: 'sr-check' }, [box, h('span', {}, [
                h('strong', { text: field.Label }),
                field.Description ? h('br') : null,
                field.Description ? h('span', { class: 'sr-muted', text: field.Description }) : null
            ])]);
        }

        // One step of the run, on the Run tab: its number, its on/off box and where its settings are.
        function stepControl(field, number) {
            fields[field.Name] = fields[field.Name] || field;
            var box = h('input', { type: 'checkbox', checked: values[field.Name] === 'true',
                onchange: function () { setValue(field.Name, box.checked ? 'true' : 'false'); } });
            onRedraw(field.Name, function () { box.checked = values[field.Name] === 'true'; });
            var where = STEP_TAB[field.Name];
            var warning = (page.StepWarnings || {})[field.Name];
            var link = where.Id === 'Find'
                ? h('a', { class: 'sr-link', href: FINDER_PAGE, text: where.Name + ' tab', onclick: leaveFor(FINDER_PAGE) })
                : h('a', { class: 'sr-link', href: '#', text: where.Name + ' tab', onclick: function (e) { e.preventDefault(); showTab(where.Id); } });
            return h('label', { class: 'sr-check sr-step' }, [h('span', { class: 'sr-stepno', text: number + '.' }), box, h('span', {}, [
                h('strong', { text: field.Label }),
                stepTag(field.Name),
                h('br'),
                h('span', { class: 'sr-muted', text: (STEP_NOTE[field.Name] || field.Description) + ' Settings: ' }),
                link,
                // Why the step won't do real work as things stand (not set up yet).
                warning ? h('div', { class: 'sr-stepwarn', text: '⚠ ' + warning }) : null
            ])]);
        }

        function selectControl(field) {
            var select = h('select', { id: 'sr_' + field.Name, onchange: function () { setValue(field.Name, select.value); } });
            function fill() {
                var current = values[field.Name] || '';
                select.innerHTML = '';
                var choices = choicesFor(field);
                if (field.Source === 'DefaultLanguage' && choices.every(function (c) { return c.Value !== current; })) {
                    values[field.Name] = current = '';
                }
                choices.forEach(function (c) { select.appendChild(h('option', { value: c.Value, text: c.Name })); });
                select.value = current;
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
                // Picked ones first, so they're easy to see in a long list.
                choices.slice().sort(function (a, b) {
                    return (selected.indexOf(b.Value) >= 0) - (selected.indexOf(a.Value) >= 0);
                }).forEach(function (c) {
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
            var input;
            if (field.Kind === 'multiline') {
                input = h('textarea', { id: 'sr_' + field.Name, rows: field.Lines || 6 });
            } else {
                input = h('input', { id: 'sr_' + field.Name, type: field.Kind === 'int' ? 'number' : 'text', min: field.Min, max: field.Max, step: field.Kind === 'int' ? 1 : null });
                if (field.Kind === 'int') numberWidth(input, field);
            }
            input.value = values[field.Name] || '';
            input.addEventListener('input', function () { setValue(field.Name, input.value); });
            redraw[field.Name] = function () { input.value = values[field.Name] || ''; };

            var control = input;
            if (field.Kind === 'folder') {
                var browse = h('button', { type: 'button', class: 'sr-btn', text: 'Browse…', onclick: function () {
                    require(['directorybrowser'], function (DirectoryBrowser) {
                        var picker = new DirectoryBrowser();
                        picker.show({
                            header: field.Label,
                            path: input.value,
                            includeFiles: false,
                            callback: function (path) {
                                if (path) { input.value = path; setValue(field.Name, path); }
                                picker.close();
                            }
                        });
                    });
                } });
                control = h('div', { class: 'sr-row' }, [input, browse]);
            }
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), control, description(field)]);
        }

        function fieldControl(field) {
            fields[field.Name] = field;
            var node = field.Kind === 'bool' ? boolControl(field)
                : field.Kind === 'multiselect' ? multiSelectControl(field)
                : field.Kind === 'select' ? selectControl(field)
                : textControl(field);
            // Settings that only show with another one on are set in a little.
            if (field.VisibleIf && (field.VisibleIf.Is === 'IsTrue' || field.VisibleIf.Is === 'IsEqual')) node.classList.add('sr-indent');
            rows[field.Name] = node;
            return node;
        }

        // ---------------------------------------------------------------- the page's own parts

        // One run does every step that is ticked below, in order. It starts and stops here.
        function runWidget() {
            var box = h('div', { class: 'sr-status', id: 'srRunStatus', role: 'status' });
            showStatus(box, page.Status);
            return h('div', { class: 'sr-card' }, [
                h('h3', { text: 'Run' }),
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn sr-primary', text: '▶ Run now', onclick: runNow }),
                    h('button', { type: 'button', class: 'sr-btn', text: '■ Stop', onclick: stopRun }),
                    h('button', { type: 'button', class: 'sr-btn', id: 'srFindOnly', text: '🔍 Find subtitles only', onclick: findOnly,
                        title: 'Runs only step 1 (Find subtitles) now: straight to the videos Emby lists without a subtitle, until today\'s downloads run out. No track is removed and no video is changed.' }),
                    h('span', { class: 'sr-muted', text: 'Run now saves your settings, then does every step ticked below, in that order. Find subtitles only does just step 1. Scheduled runs: Scheduled Tasks → SubTools → SubTools run.' })
                ]),
                runModes(),
                box,
                h('div', { class: 'sr-status', id: 'srFindOnlyStatus', role: 'status' })
            ]);
        }

        // "Ads in subtitle files": Find / Remove now, and the suggestions the last one found for "Text to remove".
        function adsWidget() {
            var box = h('div', { class: 'sr-status', id: 'srAdStatus', role: 'status' });
            var list = h('div', { id: 'srAdSuggestions' });
            var logLink = h('a', { class: 'sr-btn', id: 'srAdLog', target: '_blank', rel: 'noopener', text: '📄 Open the log ↗', style: 'display:none' });
            function start(findOnly) {
                if (!findOnly && !window.confirm('Remove the ads from every .srt file next to the videos in your libraries? Each changed file is backed up first.')) return;
                save().then(function (ok) {
                    if (!ok) return;
                    postJson('SubRemover/SubtitleAds', { FindOnly: findOnly }).then(function (r) {
                        showAds(r);
                        pollAds({ State: 'InProgress' });
                    }, function (err) {
                        errorText(err).then(function (t) { showStatus(el('srAdStatus'), { Caption: 'Ads in subtitle files', Text: 'Could not start: ' + t, State: 'Failed' }); });
                    });
                });
            }
            setTimeout(function () { showAds(page.AdStatus); }, 0);
            return h('div', {}, [
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '🧪 Test run (changes nothing)', onclick: function () { start(true); } }),
                    h('button', { type: 'button', class: 'sr-btn', text: '🧹 Remove ads now', onclick: function () { start(false); } }),
                    logLink
                ]),
                h('div', { class: 'sr-muted', text: 'Every .srt file next to the videos in your libraries. Test run only lists what would go, file by file and line by line, in its log; Remove takes it out and backs each file up. No video is changed.' }),
                box,
                list
            ]);
        }

        function showAds(r) {
            var box = el('srAdStatus');
            var list = el('srAdSuggestions');
            if (!box || !r) return;
            showStatus(box, r.Status);
            var logLink = el('srAdLog');
            if (logLink) {
                logLink.style.display = r.LogUrl ? '' : 'none';
                if (r.LogUrl) logLink.href = r.LogUrl;
            }
            list.innerHTML = '';
            var items = (r.Suggestions || []);
            var current = (values.SubtitleAdText || '').toLowerCase().split(/\r?\n/).map(function (l) { return l.trim(); });
            items = items.filter(function (s) { return current.indexOf(s.Entry.toLowerCase()) < 0; });
            if (!items.length) return;
            var boxes = [];
            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th'), h('th', { text: 'Suggested text' }), h('th', { text: 'Times found' }), h('th', { text: 'Found in' })])]);
            items.forEach(function (s) {
                var b = h('input', { type: 'checkbox' });
                b._entry = s.Entry;
                boxes.push(b);
                table.appendChild(h('tr', {}, [
                    h('td', {}, [b]),
                    h('td', {}, [h('div', { class: 'sr-file', text: s.Entry }), h('div', { class: 'sr-folder', text: 'e.g. "' + s.Example + '"' })]),
                    h('td', { text: s.Times.toLocaleString() }),
                    h('td', {}, [h('div', { text: s.Titles + (s.Titles === 1 ? ' film or show' : ' films or shows') }), h('div', { class: 'sr-folder', text: s.TitleNames })])
                ]));
            });
            var add = h('button', { type: 'button', class: 'sr-btn', text: 'Add ticked to the list', onclick: function () {
                var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b._entry; });
                if (!picked.length) return;
                var text = (values.SubtitleAdText || '').replace(/\s+$/, '');
                setValue('SubtitleAdText', (text ? text + '\n' : '') + picked.join('\n'));
                if (redraw.SubtitleAdText) redraw.SubtitleAdText();
                showAds(r);
            } });
            // The explanation above the list, the list in a box a few rows high (like the clean-up list), the button under it.
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(h('div', { class: 'sr-help', text: 'Found in your subtitle files, not on the list yet. Tick the ones that are ads, add them, then click Save.' }));
            list.appendChild(scroller);
            list.appendChild(h('div', { class: 'sr-buttons' }, [add]));
            fitRows(scroller, table, 5);
        }

        var adTimer;
        function pollAds(status) {
            clearTimeout(adTimer);
            if (hidden) return;
            if (!status || status.State !== 'InProgress') return;
            adTimer = setTimeout(function () {
                getJson('SubRemover/SubtitleAds/Status').then(function (r) {
                    showAds(r);
                    pollAds(r.Status);
                }, function () { pollAds(status); });
            }, 4000);
        }

        // "Timing of subtitle files": one button that follows the Test mode for steps 3 to 5 (and its exception), like
        // step 5 of a run. In test it only measures and logs, and keeps what it found as a plan, so the first real timing
        // run goes straight to fixing.
        function timingTestOnly() { return values.DryRun === 'true' && values.SubtitleFilesInTestMode !== 'true'; }

        function timingWidget() {
            var box = h('div', { class: 'sr-status', id: 'srTimingStatus', role: 'status' });
            var logLink = h('a', { class: 'sr-btn', id: 'srTimingLog', target: '_blank', rel: 'noopener', text: '📄 Open the log ↗', style: 'display:none' });
            var button = h('button', { type: 'button', class: 'sr-btn', onclick: function () { start(timingTestOnly()); } });
            var tag = h('span', { class: 'sr-mode' });
            var note = h('span', { class: 'sr-modenote' });
            function update() {
                var test = timingTestOnly();
                button.textContent = test ? '🔍 Check timing now' : '⏱ Fix timing now';
                tag.className = 'sr-mode sr-mode-' + (test ? 'test' : 'real');
                tag.textContent = test ? 'TEST ONLY' : 'FOR REAL';
                note.textContent = test
                    ? 'measures and logs, changes nothing (Test mode for steps 3 to 5 is on)'
                    : 'moves and deletes files that are off, each backed up first';
            }
            modeRedraw.push(update);
            update();
            function start(testOnly) {
                if (!testOnly && !window.confirm('Fix the timing of every .srt file next to the videos in your libraries? Files that are off get moved, and out-of-sync copies of a language that has an in-sync one get deleted. Each one is backed up first.')) return;
                save().then(function (ok) {
                    if (!ok) return;
                    var over = el('srTimingStartOver');
                    postJson('SubRemover/SubtitleTiming', { TestOnly: testOnly, StartOver: !!(over && over.checked) }).then(function (r) {
                        if (over) over.checked = false;
                        showTiming(r);
                        pollTiming({ State: 'InProgress' });
                    }, function (err) {
                        errorText(err).then(function (t) { showStatus(el('srTimingStatus'), { Caption: 'Subtitle file timing', Text: 'Could not start: ' + t, State: 'Failed' }); });
                    });
                });
            }
            setTimeout(function () { showTiming(page.TimingStatus); }, 0);
            return h('div', {}, [
                h('div', { class: 'sr-buttons' }, [button, h('span', { class: 'sr-modebox' }, [tag, note]), logLink]),
                h('label', { class: 'sr-check' }, [h('input', { type: 'checkbox', id: 'srTimingStartOver' }),
                    h('span', { text: 'Start over: measure every file again, even ones found good before (otherwise a stopped check carries on, and files already checked are skipped)' })]),
                h('div', { class: 'sr-muted', text: 'Checks the timing of every .srt file next to the videos in your libraries now, without waiting for a run. Each file is measured against the speech in the video; files are only moved as a whole, never stretched, and no video is changed. It follows the Test mode for steps 3 to 5 on the Run tab, like step 5 of a run: in test it only lists each file and how far off it is in its log, and keeps that, so the first real check fixes them straight away and only measures again the videos whose files changed since. Reading a video\'s audio is the slow part.' }),
                box
            ]);
        }

        function showTiming(r) {
            var box = el('srTimingStatus');
            if (!box || !r) return;
            showStatus(box, r.Status);
            var logLink = el('srTimingLog');
            if (logLink) {
                logLink.style.display = r.LogUrl ? '' : 'none';
                if (r.LogUrl) logLink.href = r.LogUrl;
            }
        }

        var timingTimer;
        function pollTiming(status) {
            clearTimeout(timingTimer);
            if (hidden) return;
            if (!status || status.State !== 'InProgress') return;
            timingTimer = setTimeout(function () {
                getJson('SubRemover/SubtitleTiming/Status').then(function (r) {
                    showTiming(r);
                    pollTiming(r.Status);
                }, function () { pollTiming(status); });
            }, 4000);
        }

        // ---------------------------------------------------------------- built-in subtitle timing record

        function builtInTimingWidget() {
            var show = h('select', { id: 'srBuiltInShow', title: 'Which videos to list', onchange: function () { loadBuiltIn(); } }, [
                h('option', { value: 'problems', text: 'Tracks that need a look' }),
                h('option', { value: 'off', text: 'Tracks that were off (fixed or not)' }),
                h('option', { value: 'all', text: 'All checked videos' })
            ]);
            return h('div', {}, [
                h('h3', { text: 'Built-in subtitles' }),
                h('div', { class: 'sr-muted', text: 'The timing check also measures the text subtitle tracks inside your videos. A track that is off by a fixed amount gets a corrected .srt file next to the video; the video itself is never changed. A track that drifts or doesn\'t match the speech can\'t be fixed that way and is only listed here.' }),
                h('div', { class: 'sr-buttons' }, [h('span', { text: 'Show' }), show, h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadBuiltIn(); } })]),
                h('div', { class: 'sr-status', id: 'srBuiltInStatus', role: 'status' }),
                h('div', { id: 'srBuiltInList' })
            ]);
        }

        function loadBuiltIn() {
            var list = el('srBuiltInList');
            var status = el('srBuiltInStatus');
            if (!list || !status) return;
            var show = el('srBuiltInShow');
            getJson('SubRemover/BuiltInTiming', { Show: show ? show.value : 'problems' }).then(function (r) {
                drawBuiltIn(r, show ? show.value : 'problems');
            }, function (err) {
                errorText(err).then(function (t) { showStatus(status, { Caption: 'Built-in subtitles', Text: 'Couldn\'t load the list: ' + t, State: 'Failed' }); });
            });
        }

        function drawBuiltIn(r, show) {
            var list = el('srBuiltInList');
            var status = el('srBuiltInStatus');
            list.innerHTML = '';
            if (!r.Videos) {
                showStatus(status, { Caption: 'Built-in subtitles', State: 'None', Text: 'Nothing checked yet. Tick "check the subtitles built into videos too" above, then use the timing button above or a run with step 5.' });
                return;
            }
            showStatus(status, { Caption: 'Built-in subtitles', State: builtInOpen(r) ? 'Warning' : 'Succeeded', Text: builtInSummary(r) });
            if (!r.Items.length) {
                list.appendChild(h('div', { class: 'sr-muted', text: show === 'problems' ? 'No track needs a look.' : 'No videos to show.' }));
                return;
            }
            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', { text: 'Video' }), h('th', { text: 'Built-in tracks' }), h('th', { text: 'Checked' })])]);
            r.Items.forEach(function (item) {
                table.appendChild(h('tr', {}, [
                    h('td', {}, [h('div', { class: 'sr-file', text: item.File }), h('div', { class: 'sr-folder', text: item.Folder })]),
                    h('td', {}, item.Tracks.map(function (t) {
                        return h('div', { class: 'sr-change', title: t.Measured || '', style: t.Problem ? 'color: var(--sr-warn)' : '' }, [
                            h('b', { text: t.Track + ': ' }), t.Text]);
                    })),
                    h('td', { text: item.Checked })
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(h('div', { class: 'sr-card' }, [scroller]));
            if (r.Matching > r.Items.length) list.appendChild(h('div', { class: 'sr-muted', text: 'Showing the first ' + r.Items.length + ' of ' + r.Matching + ' videos.' }));
            fitRows(scroller, table, 6);
        }

        // A long list scrolls in a box as high as its first rows (as the Backups tab's clean-up list does), so the page
        // stays short.
        function fitRows(scroller, table, rows) {
            if (table.rows.length <= rows + 1) return;   // rows[0] is the header
            var last = table.rows[rows];
            // Never taller than 22em, so tall rows (long reasons) still scroll in a short box like the Errors list.
            // Drawn while its tab is hidden, rows have no height yet: the 22em alone.
            scroller.style.maxHeight = last.offsetHeight ? 'min(' + (last.offsetTop + last.offsetHeight + 2) + 'px, 22em)' : '22em';
            scroller.style.overflowY = 'auto';
        }

        function builtInOpen(r) { return r.WouldFix + r.Off + r.Failed + (r.CopyGone || 0); }

        // The summary above the list, in plain words: only what there is (no "0 …" parts).
        function builtInSummary(r) {
            function n(count, one, many) { return count + ' ' + (count === 1 ? one : many); }
            var parts = [];
            if (r.Good) parts.push(n(r.Good, 'is in sync', 'are in sync'));
            if (r.Fixed) parts.push(n(r.Fixed, 'was off and now has a corrected .srt next to the video', 'were off and now have a corrected .srt next to the video') +
                (r.CopyGone ? ' (' + n(r.CopyGone, 'of those copies is gone', 'of those copies are gone') + ')' : ''));
            if (r.Covered) parts.push(n(r.Covered, 'is off, but another subtitle file in its language is in sync, so nothing is needed', 'are off, but another subtitle file in their language is in sync, so nothing is needed'));
            if (r.WouldFix) parts.push(n(r.WouldFix, 'is off and gets a corrected copy at the next real timing check', 'are off and get a corrected copy at the next real timing check'));
            if (r.Off) parts.push(n(r.Off, 'is off in a way a shift can\'t fix (it drifts or doesn\'t match the speech)', 'are off in a way a shift can\'t fix (they drift or don\'t match the speech)'));
            if (r.Failed) parts.push(n(r.Failed, 'couldn\'t be checked', 'couldn\'t be checked'));
            if (r.Picture) parts.push(n(r.Picture, 'is a picture subtitle, which can\'t be measured', 'are picture subtitles, which can\'t be measured'));
            if (r.TooFew) parts.push(n(r.TooFew, 'is too short to measure', 'are too short to measure'));
            if (r.NotKept) parts.push(n(r.NotKept, 'is in a language you don\'t keep, so it isn\'t measured', 'are in languages you don\'t keep, so they aren\'t measured'));
            var head = 'Checked ' + n(r.Tracks, 'track', 'tracks') + ' in ' + n(r.Videos, 'video', 'videos') + '.';
            if (!parts.length) return head;
            if (parts.length === 1) return head + ' ' + (r.Tracks === 1 ? 'It ' : 'All ') + parts[0].replace(/^\d+ /, '') + '.';
            return head + ' ' + parts.map(function (p) { return p.charAt(0).toUpperCase() + p.slice(1); }).join('. ') + '.';
        }

        // ---------------------------------------------------------------- subtitles that are off: Find subtitles looks again

        function betterWidget() {
            return h('div', {}, [
                h('h3', { text: 'Off subtitles Find subtitles looks for again' }),
                h('div', { class: 'sr-muted', text: 'Videos where no subtitle of a language is in sync, and a move can\'t fix the ones there (they drift, jump or don\'t match the speech). With "have Find subtitles look for a better one" on, Find subtitles looks for these languages in its runs until it finds a subtitle that matches the speech. A video leaves this list once the timing check finds a subtitle of each language in sync.' }),
                h('div', { class: 'sr-buttons' }, [h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadBetter(); } })]),
                h('div', { class: 'sr-status', id: 'srBetterStatus', role: 'status' }),
                h('div', { id: 'srBetterList' })
            ]);
        }

        function loadBetter() {
            var list = el('srBetterList');
            var status = el('srBetterStatus');
            if (!list || !status) return;
            getJson('SubRemover/BetterSubtitles').then(drawBetter, function (err) {
                errorText(err).then(function (t) { showStatus(status, { Caption: 'Off subtitles', Text: 'Couldn\'t load the list: ' + t, State: 'Failed' }); });
            });
        }

        function drawBetter(r) {
            var list = el('srBetterList');
            var status = el('srBetterStatus');
            list.innerHTML = '';
            if (!r.Marked) {
                showStatus(status, { Caption: 'Off subtitles', State: 'Succeeded', Text: r.Enabled
                    ? 'None marked. The timing check (step 5, or the timing button above) marks a video here when no subtitle of a language is in sync.'
                    : 'None marked, and the setting is off.' });
                return;
            }
            showStatus(status, { Caption: 'Off subtitles', State: r.Enabled ? 'Warning' : 'None', Text: r.Marked + (r.Marked === 1 ? ' video' : ' videos') +
                ' with no subtitle in sync in a language: ' + r.Looking + ' being looked for, ' + r.NewThere + ' with a new subtitle waiting for the timing check, ' +
                r.NothingYet + ' with nothing better found yet.' + (r.Enabled ? '' : ' The setting is off: Find subtitles doesn\'t look for them.') });
            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', { text: 'Video' }), h('th', { text: 'Language' }), h('th', { text: 'What is off' }), h('th', { text: 'Find subtitles' })])]);
            r.Items.forEach(function (item) {
                table.appendChild(h('tr', {}, [
                    h('td', { style: 'min-width: 18em' }, [h('div', { class: 'sr-file', text: item.File }), h('div', { class: 'sr-folder', text: item.Folder }), h('div', { class: 'sr-muted', text: 'Marked ' + item.Since })]),
                    h('td', { text: item.Languages }),
                    h('td', {}, item.Why.map(function (w) { return h('div', { class: 'sr-change', text: w }); })),
                    h('td', { style: 'min-width: 14em' }, [h('span', { class: 'sr-mode ' + (item.State === 'new' ? 'sr-mode-real' : item.State === 'off' ? 'sr-mode-off' : 'sr-mode-test'),
                        text: item.State === 'new' ? 'NEW ONE THERE' : item.State === 'nothing' ? 'NOTHING YET' : item.State === 'off' ? 'NOT LOOKED FOR' : 'LOOKING' }),
                        h('div', { class: 'sr-muted', text: item.Status })])
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(h('div', { class: 'sr-card' }, [scroller]));
            if (r.Marked > r.Items.length) list.appendChild(h('div', { class: 'sr-muted', text: 'Showing the first ' + r.Items.length + ' of ' + r.Marked + ' videos.' }));
            fitRows(scroller, table, 6);
        }

        function quickSetupWidget() {
            return h('div', { class: 'sr-buttons' }, [
                h('button', { type: 'button', class: 'sr-btn', text: 'Quick setup: English + no language', onclick: function () {
                    values.KeepLanguages = 'eng';
                    values.KeepUndefined = 'true';
                    Object.keys(redraw).forEach(function (k) { redraw[k](); });
                    applyConditions();
                    save();
                } }),
                h('span', { class: 'sr-muted', text: 'Keeps English and subtitles with no language, and saves.' })
            ]);
        }

        function restoreWidget() {
            var count = h('p', { class: 'sr-help', id: 'srBackupCount', text: page.BackupCount || '' });
            var status = h('div', { class: 'sr-status', id: 'srRestoreStatus', role: 'status' });
            var list = h('div', { id: 'srRestoreList' });
            var show = h('select', { id: 'srRestoreShow', title: 'Which backups to list', onchange: function () {
                // The list is open: show it again with the new choice; otherwise just fill in that kind's reasons.
                if (el('srRestoreList').childNodes.length) listBackups(); else loadReasons();
            } }, [
                h('option', { value: 'all', text: 'All backups' }),
                h('option', { value: 'videos', text: 'Video files only' }),
                h('option', { value: 'subtitles', text: 'Subtitle files (.srt) only' })
            ]);
            // Filled with the reasons (and counts) the server finds once the list is shown.
            var why = h('select', { id: 'srRestoreWhy', title: 'Why the backup was made', onchange: function () {
                if (el('srRestoreList').childNodes.length) listBackups();
            } }, [h('option', { value: 'any', text: 'Any reason' })]);
            return h('div', {}, [
                count,
                h('div', { class: 'sr-buttons' }, [
                    h('label', { class: 'sr-muted', text: 'Show' }), show,
                    h('label', { class: 'sr-muted', text: 'Why' }), why,
                    h('button', { type: 'button', class: 'sr-btn', text: '↺ Restore originals from backups…', onclick: listBackups }),
                    h('span', { class: 'sr-muted', text: 'Lists the files with a backup to choose from. Nothing is restored until you confirm.' })
                ]),
                status,
                list,
                cleanupWidget()
            ]);
        }

        // Old backups are deleted by every run. This does it now, and also finds backup files in the libraries that
        // are on no list (left behind by versions before 1.0.9). The first click only counts, and lists the files.
        // The server does the looking off the request and keeps the count, so it is still here after this page is
        // drawn again or Emby restarts (up to 1.0.9 the count was lost then, and nothing showed).
        var cleanupTimer = null;
        function cleanupWidget() {
            var status = h('div', { class: 'sr-status', role: 'status' });
            var files = h('div', { class: 'sr-cleanup-files' });
            var confirmBtn = h('button', { type: 'button', class: 'sr-btn sr-danger', text: '🗑 Delete them', onclick: deleteThem });
            confirmBtn.style.display = 'none';
            var key = null;
            var findBtn = h('button', { type: 'button', class: 'sr-btn', text: '🧹 Clean up old backup files…', onclick: find });
            function failed(what) {
                return function (err) {
                    errorText(err).then(function (t) { showStatus(status, { Caption: 'Clean up', Text: what + ' failed: ' + t, State: 'Failed' }); });
                    findBtn.disabled = false;
                    confirmBtn.disabled = false;
                };
            }
            // Like the restore list: every file marked to delete has a tick box, ticked at first unless it may be the only copy. Only ticked files are deleted.
            var boxes = [];
            var all = h('input', { type: 'checkbox', title: 'Select all / none', onchange: function () {
                boxes.forEach(function (b) { b.checked = all.checked; });
                updateButton();
            } });
            function ticked() { return boxes.filter(function (b) { return b.checked; }); }
            // "Select by reason": ticks only the files with that reason (Past its time, On no list...) and unticks the rest.
            // The reason is the Why text before its brackets, so "Past its time (made 2026-12-08)" counts as "Past its time".
            function reasonOf(why) { var i = (why || '').indexOf(' ('); return i > 0 ? why.slice(0, i) : (why || ''); }
            var reasonPick = h('select', { title: 'Tick only the files with this reason', style: 'width: auto', onchange: function () {
                var v = reasonPick.value;
                if (!v) return;
                boxes.forEach(function (b) { b.checked = v === '*all' ? true : v === '*none' ? false : b.getAttribute('data-reason') === v; });
                updateButton();
            } });
            var reasonRow = h('div', { class: 'sr-buttons' }, [h('label', { class: 'sr-muted', text: 'Select by reason' }), reasonPick]);
            function fillReasons() {
                var counts = {}, order = [];
                boxes.forEach(function (b) {
                    var r = b.getAttribute('data-reason');
                    if (!(r in counts)) { counts[r] = 0; order.push(r); }
                    counts[r]++;
                });
                reasonPick.textContent = '';
                reasonPick.appendChild(h('option', { value: '', text: 'Choose…' }));
                reasonPick.appendChild(h('option', { value: '*all', text: 'All (' + boxes.length + ')' }));
                order.forEach(function (r) { reasonPick.appendChild(h('option', { value: r, text: r + ' (' + counts[r] + ')' })); });
                reasonPick.appendChild(h('option', { value: '*none', text: 'None' }));
                // Only worth showing when the list holds more than one reason.
                reasonRow.style.display = order.length > 1 ? '' : 'none';
            }
            function updateButton() {
                var n = ticked().length;
                confirmBtn.disabled = n === 0;
                confirmBtn.textContent = n === 0 ? '🗑 Delete selected' : n === 1 ? '🗑 Delete this file' : n === boxes.length ? '🗑 Delete all ' + n + ' files' : '🗑 Delete ' + n + ' files';
                all.checked = n > 0 && n === boxes.length;
                all.indeterminate = n > 0 && n < boxes.length;
                // The pick still shows what is ticked only while the ticks match it; a hand change clears it.
                var v = reasonPick.value;
                if (v && !boxes.every(function (b) { return b.checked === (v === '*all' ? true : v === '*none' ? false : b.getAttribute('data-reason') === v); }))
                    reasonPick.value = '';
            }
            function listFiles(list) {
                files.textContent = '';
                boxes = [];
                reasonRow.style.display = 'none';
                if (!list || !list.length) return;
                var rows = list.map(function (f) {
                    var box = null;
                    if (f.Delete) {
                        box = h('input', { type: 'checkbox', title: 'Delete this file', onchange: updateButton });
                        box.checked = !f.Unticked;
                        box.setAttribute('data-path', f.Path);
                        box.setAttribute('data-reason', reasonOf(f.Why));
                        boxes.push(box);
                    }
                    return h('tr', { class: f.Delete ? '' : 'sr-muted' }, [
                        h('td', {}, box ? [box] : []), h('td', { class: 'sr-path', text: f.Path }), h('td', { text: f.Size || '' }), h('td', { text: f.Why || '' })
                    ]);
                });
                var table = h('table', { class: 'sr-table' }, [
                    h('thead', {}, [h('tr', {}, [h('th', {}, boxes.length ? [all] : []), h('th', { text: 'Backup file' }), h('th', { text: 'Size' }), h('th', { text: 'Why' })])]),
                    h('tbody', {}, rows)
                ]);
                // More than 10 rows: the table scrolls in a box 10 rows high, so the buttons stay in reach.
                var scroller = h('div', { class: 'sr-scroll' }, [table]);
                fillReasons();
                reasonPick.value = '';
                files.appendChild(reasonRow);
                files.appendChild(scroller);
                if (rows.length > 10) {
                    var tenth = rows[9];
                    scroller.style.maxHeight = (tenth.offsetTop + tenth.offsetHeight + 40) + 'px';
                    scroller.style.overflowY = 'auto';
                }
                updateButton();
            }
            function show(r) {
                if (!r) return;
                key = r.Key || null;
                showStatus(status, r.Status);
                listFiles(r.Files);
                findBtn.disabled = !!r.Running;
                confirmBtn.style.display = r.CanDelete && !r.Running ? '' : 'none';
                confirmBtn.disabled = r.CanDelete && boxes.length > 0 && ticked().length === 0;
                if (r.Running) watch();
                return r;
            }
            // While the server is looking or deleting. Stops when this widget is no longer on the page.
            function watch() {
                clearTimeout(cleanupTimer);
                cleanupTimer = setTimeout(function () {
                    if (!status.isConnected) return;
                    getJson('SubRemover/CleanBackups').then(function (r) {
                        show(r);
                        if (!r.Running && r.Deleted) countAgain();
                    }, watch);
                }, 3000);
            }
            function countAgain() {
                var list = el('srRestoreList');
                if (list) list.innerHTML = '';
                getJson('SubRemover/Page').then(function (p) { var c = el('srBackupCount'); if (c && p.BackupCount) c.textContent = p.BackupCount; });
            }
            function find() {
                findBtn.disabled = true;
                confirmBtn.style.display = 'none';
                files.textContent = '';
                showStatus(status, { Caption: 'Clean up', Text: 'Looking through the libraries for old backup files…', State: 'InProgress' });
                postJson('SubRemover/CleanBackups', {}).then(show, failed('Looking'));
            }
            function deleteThem() {
                var picked = ticked().map(function (b) { return b.getAttribute('data-path'); });
                if (boxes.length && !picked.length) return;
                var what = picked.length === 1 ? 'the ticked backup file' : 'the ' + picked.length + ' ticked backup files';
                var typed = window.prompt('Delete ' + what + ' for good? The videos stay as they are now, but can never be restored from these backups. Type Delete to confirm.', '');
                if (typed === null) return;
                if (typed.trim().toLowerCase() !== 'delete') {
                    showStatus(status, { Caption: 'Clean up', Text: 'Nothing deleted: type Delete to confirm.', State: 'Warning' });
                    return;
                }
                confirmBtn.disabled = true;
                findBtn.disabled = true;
                showStatus(status, { Caption: 'Clean up', Text: 'Deleting…', State: 'InProgress' });
                postJson('SubRemover/CleanBackups', { Key: key, Confirm: typed, Paths: picked.join('\n') }).then(show, failed('Deleting'));
            }
            // A count from before this page was drawn, or a look that is still going.
            getJson('SubRemover/CleanBackups').then(show, function () { });
            return h('div', {}, [
                h('div', { class: 'sr-buttons' }, [
                    findBtn, confirmBtn,
                    h('span', { class: 'sr-muted', text: 'Counts and lists the backups that are past their time, and backup files left behind in the libraries. Untick any you want to keep, or use Select by reason to tick only one kind; nothing is deleted until you confirm. Backups past their time are still deleted by the next run.' })
                ]),
                status,
                files
            ]);
        }

        // Fills the Why list with the reasons (and counts) for the chosen kind, without listing the backups.
        function loadReasons() {
            var whySelect = el('srRestoreWhy');
            var showSelect = el('srRestoreShow');
            if (!whySelect || !showSelect) return;
            getJson('SubRemover/Backups', { Show: showSelect.value, Why: 'any' }).then(function (r) { fillReasons(whySelect, r.Reasons); }, function () { });
        }

        function fillReasons(whySelect, reasons) {
            var keep = whySelect.value || 'any';
            whySelect.innerHTML = '';
            whySelect.appendChild(h('option', { value: 'any', text: 'Any reason' }));
            (reasons || []).forEach(function (x) { whySelect.appendChild(h('option', { value: x.Value, text: x.Label + ' (' + x.Count + ')' })); });
            whySelect.value = [].some.call(whySelect.options, function (o) { return o.value === keep; }) ? keep : 'any';
        }

        function listBackups() {
            var status = el('srRestoreStatus');
            var list = el('srRestoreList');
            var show = el('srRestoreShow').value;
            var whySelect = el('srRestoreWhy');
            var why = whySelect.value || 'any';
            // what one row is, for the button and confirm texts
            var noun = show === 'videos' ? ['video', 'videos'] : show === 'subtitles' ? ['subtitle file', 'subtitle files'] : ['file', 'files'];
            list.innerHTML = '';
            showStatus(status, { Text: 'Looking for backups…', State: 'InProgress' });
            getJson('SubRemover/Backups', { Show: show, Why: why }).then(function (r) {
                backupList = r;
                // The reasons for this kind of backup, with counts; a reason that's gone falls back to "Any reason".
                whySelect.innerHTML = '';
                whySelect.appendChild(h('option', { value: 'any', text: 'Any reason' }));
                (r.Reasons || []).forEach(function (x) { whySelect.appendChild(h('option', { value: x.Value, text: x.Label + ' (' + x.Count + ')' })); });
                whySelect.value = [].some.call(whySelect.options, function (o) { return o.value === why; }) ? why : 'any';
                if (r.Refusal) { showStatus(status, { Caption: 'Restore', Text: r.Refusal, State: 'Warning' }); return; }
                showStatus(status, { Caption: 'Restore', State: 'Warning', Text:
                    'Tick the ' + noun[1] + ' to restore, then click Restore selected. Each one is replaced by the original from its backup, ' +
                    'undoing everything SubRemover changed in it.' +
                    (show === 'subtitles' ? '' : ' Subtitle files SubRemover saved next to restored videos stay.') +
                    (r.Total > r.Items.length ? ' Only the newest ' + r.Items.length + ' of ' + r.Total + ' are listed; restore older ones in another go.' : '') });

                var boxes = [];
                var restoreBtn = h('button', { type: 'button', class: 'sr-btn sr-danger', text: 'Restore selected', disabled: true, onclick: restoreSelected });
                var deleteBtn = h('button', { type: 'button', class: 'sr-btn', text: '🗑 Delete selected backups', disabled: true, onclick: deleteSelected });
                function updateButton() {
                    var n = boxes.filter(function (b) { return b.checked; }).length;
                    restoreBtn.disabled = n === 0;
                    deleteBtn.disabled = n === 0;
                    restoreBtn.textContent = n === 0 ? 'Restore selected' : n === 1 ? 'Restore this ' + noun[0] : 'Restore ' + n + ' ' + noun[1];
                    deleteBtn.textContent = n === 0 ? '🗑 Delete selected backups' : n === 1 ? '🗑 Delete this backup' : '🗑 Delete ' + n + ' backups';
                    all.checked = n > 0 && n === boxes.length;
                }
                var all = h('input', { type: 'checkbox', title: 'Select all', onchange: function () {
                    boxes.forEach(function (b) { b.checked = all.checked; });
                    updateButton();
                } });
                var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', {}, [all]), h('th', { text: show === 'videos' ? 'Video' : show === 'subtitles' ? 'Subtitle file' : 'File' }), h('th', { text: 'Backup made' })])]);
                r.Items.forEach(function (item, i) {
                    var box = h('input', { type: 'checkbox', 'data-index': String(i), onchange: updateButton });
                    boxes.push(box);
                    table.appendChild(h('tr', {}, [
                        h('td', {}, [box]),
                        h('td', {}, [h('div', { class: 'sr-file', text: item.File }), h('div', { class: 'sr-folder', text: item.Folder }),
                            item.Missing ? h('div', { class: 'sr-folder', text: 'Backup missing — will be skipped.' }) : null,
                            item.Newer ? h('div', { class: 'sr-folder', text: 'The file there now is a newer copy than the one SubTools changed. It is restored only when this line is the only one ticked, and the newer copy is then kept beside it (name ends in .subtools-newer).' }) : null]
                            .concat((item.Changes || []).map(function (line) { return h('div', { class: 'sr-change', text: line }); }))
                            .concat(item.ChangesNote ? [h('div', { class: 'sr-change sr-unrecorded', text: item.ChangesNote })] : [])),
                        h('td', { text: item.Made })
                    ]));
                });

                function restoreSelected() {
                    var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b.getAttribute('data-index'); });
                    if (!picked.length) return;
                    var what = picked.length === 1 ? 'this ' + noun[0] : 'these ' + picked.length + ' ' + noun[1];
                    if (!window.confirm('Restore ' + what + '? Each one is replaced by its original from the backup, undoing what SubRemover changed.')) return;
                    restoreBtn.disabled = true;
                    postJson('SubRemover/Restore', { Key: backupList.Key, Indexes: picked.join(','), Show: show, Why: why }).then(function (s) {
                        showStatus(status, s);
                        list.innerHTML = '';
                    }, function (err) {
                        errorText(err).then(function (t) { showStatus(status, { Caption: 'Restore', Text: 'Restore failed: ' + t, State: 'Failed' }); });
                        restoreBtn.disabled = false;
                    });
                }

                // Deleting a backup can't be undone, so the word has to be typed (any capitals); the server checks it too.
                function deleteSelected() {
                    var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b.getAttribute('data-index'); });
                    if (!picked.length) return;
                    var what = picked.length === 1 ? 'this backup' : 'these ' + picked.length + ' backups';
                    var typed = window.prompt('Delete ' + what + ' for good? The ' + (picked.length === 1 ? noun[0] : noun[1]) +
                        ' stay as they are now, but can never be restored. Type Delete to confirm.', '');
                    if (typed === null) return;
                    if (typed.trim().toLowerCase() !== 'delete') {
                        showStatus(status, { Caption: 'Restore', Text: 'Nothing deleted: type Delete to confirm.', State: 'Warning' });
                        return;
                    }
                    deleteBtn.disabled = true;
                    postJson('SubRemover/DeleteBackups', { Key: backupList.Key, Indexes: picked.join(','), Show: show, Why: why, Confirm: typed }).then(function (s) {
                        showStatus(status, s);
                        list.innerHTML = '';
                        getJson('SubRemover/Page').then(function (p) { var c = el('srBackupCount'); if (c && p.BackupCount) c.textContent = p.BackupCount; });
                    }, function (err) {
                        errorText(err).then(function (t) { showStatus(status, { Caption: 'Restore', Text: 'Delete failed: ' + t, State: 'Failed' }); });
                        deleteBtn.disabled = false;
                    });
                }

                // More than 10 rows: the table scrolls in a box 10 rows high, so the buttons stay in reach.
                var scroller = h('div', { class: 'sr-scroll' }, [table]);
                list.appendChild(h('div', { class: 'sr-card' }, [scroller, h('div', { class: 'sr-buttons' }, [restoreBtn, deleteBtn,
                    h('button', { type: 'button', class: 'sr-btn', text: 'Cancel', onclick: function () { list.innerHTML = ''; showStatus(status, null); } })])]));
                if (r.Items.length > 10) {
                    var tenth = table.rows[10];   // rows[0] is the header
                    scroller.style.maxHeight = (tenth.offsetTop + tenth.offsetHeight + 2) + 'px';
                    scroller.style.overflowY = 'auto';
                }
            }, function (err) {
                errorText(err).then(function (t) { showStatus(status, { Caption: 'Restore', Text: 'Couldn\'t list the backups: ' + t, State: 'Failed' }); });
            });
        }

        // The Logs tab's filter: value sent to the server, and its label (the count is added after each load).
        var LOG_FILTERS = [
            ['all', 'Everything'],
            ['Videos', 'Videos (tracks removed or changed)'],
            ['SubtitleFiles', 'Subtitle files (.srt: ads, timing, extracted)'],
            ['HashDownloads', 'Hash-matched subtitle downloads'],
            ['Ocr', 'OCR (picture subtitles to text)'],
            ['problems', 'Problems (warnings and errors)']
        ];

        // One Logs tab for every tool. Each tool keeps its own logs; the first list picks whose are shown.
        var LOG_SOURCES = {
            remover: { name: 'Remove and fix subtitles', view: 'SubRemover/LogView', filters: null },
            finder: { name: 'Find subtitles', view: 'SubTools/Finder/LogView', filters: ['all', 'problems'] }
        };

        function logSource() {
            var s = el('srLogSource');
            return LOG_SOURCES[s && s.value] || LOG_SOURCES.remover;
        }

        function fillLogList(names) {
            var select = el('srLogPick');
            select.innerHTML = '';
            (names || []).forEach(function (n) { select.appendChild(h('option', { value: n, text: n })); });
            if (!(names || []).length) select.appendChild(h('option', { value: '', text: 'No runs yet' }));
        }

        function fillLogFilters() {
            var show = el('srLogShow');
            var keep = logSource().filters;
            show.innerHTML = '';
            LOG_FILTERS.forEach(function (f) { if (!keep || keep.indexOf(f[0]) >= 0) show.appendChild(h('option', { value: f[0], text: f[1] })); });
        }

        function switchLogSource() {
            fillLogFilters();
            el('srLogText').value = '';
            if (logSource() === LOG_SOURCES.remover) { fillLogList(page.Logs); loadLog(null); return; }
            fillLogList([]);
            getJson('SubTools/Finder/Page').then(function (p) { fillLogList(p.Logs); }, function () { });
            loadLog(null);
        }

        function logsWidget() {
            var source = h('select', { id: 'srLogSource', onchange: switchLogSource });
            Object.keys(LOG_SOURCES).forEach(function (k) { source.appendChild(h('option', { value: k, text: LOG_SOURCES[k].name })); });
            var select = h('select', { id: 'srLogPick', onchange: function () { loadLog(select.value); } });
            (page.Logs || []).forEach(function (n) { select.appendChild(h('option', { value: n, text: n })); });
            if (!(page.Logs || []).length) select.appendChild(h('option', { value: '', text: 'No runs yet' }));
            var show = h('select', { id: 'srLogShow', onchange: function () { loadLog(select.value); } });
            LOG_FILTERS.forEach(function (f) { show.appendChild(h('option', { value: f[0], text: f[1] })); });
            var details = h('input', { type: 'checkbox', id: 'srLogHideDetails', onchange: function () { loadLog(select.value); } });
            return h('div', {}, [
                h('div', { class: 'sr-field' }, [
                    h('label', { for: 'srLogSource', text: 'Tool' }),
                    source
                ]),
                h('div', { class: 'sr-field' }, [
                    h('label', { for: 'srLogPick', text: 'Logs' }),
                    select,
                    h('div', { class: 'sr-help', text: 'Pick an older run to see its log.' })
                ]),
                h('div', { class: 'sr-field' }, [
                    h('label', { for: 'srLogShow', text: 'Show' }),
                    show,
                    h('div', { class: 'sr-help', text: 'Only the lines about videos, subtitle files, downloads, OCR or problems. Open in a new window and Download always give the whole log.' })
                ]),
                h('label', { class: 'sr-check' }, [details, h('span', { text: 'Hide details (Debug lines: every video looked at, even when nothing was done)' })]),
                h('div', { class: 'sr-buttons' }, [
                    h('a', { class: 'sr-btn', id: 'srLogOpen', target: '_blank', rel: 'noopener', text: 'Open in a new window ↗' }),
                    h('a', { class: 'sr-btn', id: 'srLogDownload', text: '⬇ Download' }),
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadLog(select.value); } })
                ]),
                h('textarea', { id: 'srLogText', rows: 24, readonly: true, spellcheck: 'false' })
            ]);
        }

        function loadLog(name) {
            var select = el('srLogPick');
            if (!select) return;
            // No name (opening the tab): the server sends the newest log, including runs since this page was opened.
            var source = logSource();
            var show = el('srLogShow');
            var hide = el('srLogHideDetails');
            getJson(source.view, { Name: name || '', Show: show ? show.value : 'all', HideDetails: !!(hide && hide.checked) }).then(function (r) {
                if (logSource() !== source) return;   // switched tools while this was loading
                el('srLogText').value = r.Text || '';
                if (show) {
                    [].forEach.call(show.options, function (o) {
                        var f = LOG_FILTERS.filter(function (x) { return x[0] === o.value; })[0];
                        var n = r.Counts ? r.Counts[o.value] : undefined;
                        o.textContent = f[1] + (n === undefined ? '' : ' - ' + n);
                    });
                }
                var has = !!r.Name;
                [['srLogOpen', r.OpenUrl], ['srLogDownload', r.DownloadUrl]].forEach(function (x) {
                    var a = el(x[0]);
                    a.style.display = has ? '' : 'none';
                    if (has) a.href = x[1];
                });
                if (has) {
                    if (![].some.call(select.options, function (o) { return o.value === r.Name; })) {
                        select.insertBefore(h('option', { value: r.Name, text: r.Name }), select.firstChild);
                    }
                    select.value = r.Name;
                }
            }, function (err) {
                errorText(err).then(function (t) { el('srLogText').value = 'Couldn\'t read the log: ' + t; });
            });
        }

        // ---------------------------------------------------------------- Errors tab

        function errorsWidget() {
            return h('div', {}, [
                h('h3', { text: 'Videos that failed' }),
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: loadErrors }),
                    h('span', { class: 'sr-muted', text: 'Videos that failed in recent runs. Tick some to retry them.' })
                ]),
                h('div', { class: 'sr-status', id: 'srErrorsStatus', role: 'status' }),
                h('div', { id: 'srErrorsList' }),
                h('h3', { text: 'What\'s been going on' }),
                h('div', { class: 'sr-help', text: 'Every failure, skip and retry across runs, newest first (subremover-failures.log in the folder SubTools-logs in Emby\'s plugin configurations folder). Each line names the run log with the details.' }),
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
            var list = el('srErrorsList');
            var status = el('srErrorsStatus');
            if (!list) return;
            getJson('SubRemover/Failures').then(function (r) {
                historyTable(el('srFailLogTable'), r.LogText);
                el('srFailLogOpen').href = r.LogOpenUrl;
                el('srFailLogDownload').href = r.LogDownloadUrl;
                drawErrors(r);
                if (after && after.Text) showStatus(status, after);
            }, function (err) {
                errorText(err).then(function (t) { showStatus(status, { Caption: 'Errors', Text: 'Couldn\'t list the failed videos: ' + t, State: 'Failed' }); });
            });
        }

        function drawErrors(r) {
            var list = el('srErrorsList');
            var status = el('srErrorsStatus');
            list.innerHTML = '';
            var all = r.Items || [];
            // Damaged videos get their own list: no run can fix them, only a new copy of the file.
            var damaged = all.filter(function (x) { return x.Damaged; });
            var items = all.filter(function (x) { return !x.Damaged; });
            var skipped = items.filter(function (x) { return x.Skipped; }).length;
            if (!all.length) {
                showStatus(status, { Caption: 'Errors', Text: 'No video has failed since it last worked.', State: 'Succeeded' });
                return;
            }
            var parts = [];
            if (items.length) parts.push(items.length + (items.length === 1 ? ' video has' : ' videos have') + ' failed recently' +
                (r.MaxAttempts > 0 ? '; ' + skipped + ' of them ' + (skipped === 1 ? 'is' : 'are') + ' skipped by runs now (failed ' + r.MaxAttempts + ' runs in a row).'
                    : '. Stop trying is off (0), so every run tries them again.'));
            if (damaged.length) parts.push(damaged.length + (damaged.length === 1 ? ' video looks' : ' videos look') + ' damaged and ' +
                (damaged.length === 1 ? 'needs' : 'need') + ' a new copy (Damaged files, below).');
            showStatus(status, { Caption: 'Errors', State: skipped || damaged.length ? 'Warning' : 'None', Text: parts.join(' ') });
            if (items.length) list.appendChild(errorCard(r, items, false, status));
            if (damaged.length) {
                list.appendChild(h('h3', { text: 'Damaged files: replace these' }));
                list.appendChild(h('div', { class: 'sr-help', text: 'Their picture and sound stop more than a minute before the end the file gives (cut short, or blank at the end). ' +
                    'SubTools left them unchanged and runs skip them. Put a new copy in place under the same name and the next run tries it by itself.' }));
                list.appendChild(errorCard(r, damaged, true, status));
            }
        }

        function errorCard(r, items, damaged, status) {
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
                postJson('SubRemover/Failures/Retry', { Paths: picked.join('\n'), Now: now }).then(function (s) {
                    loadErrors(s);
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(status, { Caption: 'Errors', Text: 'Retry failed: ' + t, State: 'Failed' }); });
                    update();
                });
            }

            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', {}, [all]), h('th', { text: 'Video' }), h('th', { text: damaged ? 'Found' : 'Failed' }), h('th', { text: damaged ? 'When' : 'Last failed' })])]);
            items.forEach(function (item) {
                var box = h('input', { type: 'checkbox', onchange: update });
                box._path = item.Path;
                boxes.push(box);
                var attempts = h('details', {}, [h('summary', { class: 'sr-folder', text: 'Every attempt (' + item.Attempts.length + ')' })]
                    .concat(item.Attempts.map(function (a) {
                        return h('div', { class: 'sr-change' }, [
                            h('b', { text: a.When + ': ' }), a.Reason || '',
                            a.LogUrl ? ' ' : null,
                            a.LogUrl ? h('a', { href: a.LogUrl, target: '_blank', rel: 'noopener', text: a.LogName + ' ↗' }) : (a.LogName ? ' (' + a.LogName + ', no longer kept)' : null)
                        ]);
                    })));
                table.appendChild(h('tr', {}, [
                    h('td', {}, [box]),
                    h('td', {}, [
                        h('div', { class: 'sr-file', text: item.File }),
                        h('div', { class: 'sr-folder', text: item.Folder }),
                        h('div', { class: 'sr-change', text: item.LastReason || '' }),
                        attempts
                    ]),
                    h('td', {}, damaged
                        ? [h('div', { text: 'Damaged' }), h('div', { class: 'sr-folder', text: 'Skipped until replaced' })]
                        : [
                            h('div', { text: item.Count + (item.Count === 1 ? ' run' : ' runs') + (r.MaxAttempts > 0 ? ' of ' + r.MaxAttempts : '') }),
                            item.Skipped ? h('div', { class: 'sr-folder', text: 'Skipped by runs now' }) : null
                        ]),
                    h('td', { text: item.LastFailed })
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            var card = h('div', { class: 'sr-card' }, [scroller, h('div', { class: 'sr-buttons' }, [retryBtn, laterBtn,
                h('span', { class: 'sr-muted', text: damaged
                    ? 'Retry now tries them again anyway (for example after you fixed the file in place). Clear try count takes them off this list until a run finds them damaged again.'
                    : 'Retry now runs just these (no limit per run). Clear try count forgets their failed runs, so the next run tries them again.' })])]);
            if (items.length > 10) {
                scroller.style.maxHeight = '40em';
                scroller.style.overflowY = 'auto';
            }
            return card;
        }

        // ---- Updates: the status line, Check for updates now, and Install now when a newer release is out.

        function showUpdate(u) {
            var box = el('srUpdateStatus');
            if (!box || !u) return;
            showStatus(box, u.Status);
            var install = el('srUpdateInstall');
            install.style.display = u.Available ? '' : 'none';
            install.textContent = '⬇ Install v' + (u.Available || '') + ' now';
            var notes = el('srUpdateNotes');
            notes.style.display = u.ReleaseUrl ? '' : 'none';
            if (u.ReleaseUrl) notes.href = u.ReleaseUrl;
        }

        function startUpdate(install) {
            // Unsaved changes are saved first, so the check goes by "Install updates automatically" as the page shows it.
            (dirty ? save() : Promise.resolve(true)).then(function (ok) {
                if (!ok) return;
                postJson('SubRemover/Update', { Install: install }).then(function (u) {
                    showUpdate(u);
                    pollUpdate(u.Status);
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srUpdateStatus'), { Caption: 'Updates', Text: 'Could not start: ' + t, State: 'Failed' }); });
                });
            });
        }

        var updateTimer;
        function pollUpdate(status) {
            clearTimeout(updateTimer);
            if (hidden || !status || status.State !== 'InProgress') return;
            updateTimer = setTimeout(function () {
                getJson('SubRemover/Update/Status').then(function (u) {
                    showUpdate(u);
                    pollUpdate(u.Status);
                }, function () { pollUpdate(status); });
            }, 3000);
        }

        function updateWidget() {
            var node = h('div', {}, [
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '🔄 Check for updates now', onclick: function () { startUpdate(false); } }),
                    h('button', { type: 'button', class: 'sr-btn sr-primary', id: 'srUpdateInstall', style: 'display:none', onclick: function () { startUpdate(true); } }),
                    h('a', { class: 'sr-btn', id: 'srUpdateNotes', target: '_blank', rel: 'noopener', style: 'display:none', text: 'Release notes ↗' })
                ]),
                h('div', { class: 'sr-status', id: 'srUpdateStatus', role: 'status' })
            ]);
            // Drawn once it's on the page, since showUpdate finds its parts by id.
            setTimeout(function () { showUpdate(page.UpdateStatus); }, 0);
            return node;
        }

        var WIDGETS = { run: runWidget, quickSetup: quickSetupWidget, restore: restoreWidget, logs: logsWidget, subAds: adsWidget, subTiming: timingWidget, builtInTiming: builtInTimingWidget, betterSubs: betterWidget, errors: errorsWidget, update: updateWidget };

        // ---------------------------------------------------------------- draw

        function draw() {
            el('srTitle').textContent = page.Title;
            el('srLead').textContent = page.Description;
            var tabs = el('srTabs');
            var panels = el('srPanels');
            tabs.innerHTML = '';
            // The Save bar may sit inside a panel (above its Help): put it back before the panels are drawn again.
            var bar = view.querySelector('.sr-savebar');
            if (bar && el('srForm')) el('srForm').appendChild(bar);
            panels.innerHTML = '';
            fields = {}; rows = {}; redraw = {}; modeRedraw = [];

            page.Tabs.forEach(function (tab) {
                if (tab.OnFinderPage) return;   // drawn on the Find subtitles tab
                tabs.appendChild(h('button', { type: 'button', class: 'sr-tab', role: 'tab', 'data-tab': tab.Id, text: tab.Name,
                    onclick: function () { showTab(tab.Id); } }));
                var panel = h('section', { class: 'sr-panel', 'data-panel': tab.Id });
                var stepNo = 0;
                tab.Entries.forEach(function (e) {
                    if (e.Kind === 'heading') panel.appendChild(h('h3', { text: e.Text }));
                    else if (e.Kind === 'field') panel.appendChild(fieldControl(e.Field));
                    else if (e.Kind === 'step') panel.appendChild(stepControl(e.Field, ++stepNo));
                    else if (WIDGETS[e.Text]) panel.appendChild(WIDGETS[e.Text]());
                });
                if (tab.Help && tab.Help.length) {
                    var dl = h('dl');
                    tab.Help.forEach(function (x) { dl.appendChild(h('dt', { text: x.Setting })); dl.appendChild(h('dd', { text: x.Text })); });
                    panel.appendChild(h('div', { class: 'sr-helpbox' }, [h('h3', { text: 'Help' }), dl]));
                }
                panels.appendChild(panel);
            });
            // Finding subtitles has its own page (it has its own settings and tabs); its tab here opens that page. It sits
            // right after Run, before Remove subtitles: step 1 of a run comes first.
            var find = h('a', { class: 'sr-tab', role: 'tab', 'data-tab': 'Find', href: FINDER_PAGE,
                'aria-selected': 'false', text: 'Find subtitles', onclick: leaveFor(FINDER_PAGE) });
            var after = tabs.querySelector('[data-tab="Run"]');
            tabs.insertBefore(find, after ? after.nextSibling : tabs.firstChild);
            applyConditions();

            var start = 'Run';
            try { start = sessionStorage.getItem('subRemoverTab') || 'Run'; } catch (e) { }
            if (!page.Tabs.some(function (t) { return t.Id === start; })) start = 'Run';
            showTab(start);
        }

        // ---------------------------------------------------------------- load / save / run

        function load() {
            el('srLoadError').textContent = '';
            getJson('SubRemover/Page').then(function (p) {
                page = p;
                // Another SubTools DLL (or the old SubFinder) in the plugins folder: said at the top, with where it is.
                if (el('srBanner')) el('srBanner').textContent = p.Banner || '';
                values = Object.assign({}, p.Values);
                loaded = true;
                recheckTouched = false;
                dirty = false;
                draw();
                refreshCounts();
                setSaveStatus('');
                pollIfRunning(p.Status);
                // A Find subtitles only run that is going: its line follows it.
                getJson('SubTools/Finder/Status').then(function (r) {
                    if (r && r.Status && r.Status.State === 'InProgress') { showFindOnly(r); pollFindOnly(r.Status); }
                }, function () { });
                pollAds(p.AdStatus && p.AdStatus.Status);
                pollTiming(p.TimingStatus && p.TimingStatus.Status);
                pollUpdate(p.UpdateStatus && p.UpdateStatus.Status);
            }, function (err) {
                errorText(err).then(function (t) { el('srLoadError').textContent = 'Couldn\'t load the settings: ' + t; });
            });
        }

        function save() {
            if (!loaded) return Promise.resolve(false);
            setSaveStatus('Saving…');
            return postJson('SubRemover/Settings', { Json: JSON.stringify(values), RecheckChanged: recheckTouched }).then(function (r) {
                if (!r.Ok) {
                    setSaveStatus(r.Message);
                    return false;
                }
                values = Object.assign({}, r.Values);
                recheckTouched = false;
                Object.keys(redraw).forEach(function (k) { redraw[k](); });
                applyConditions();
                dirty = false;
                setSaveStatus('Saved.');
                if (window.Dashboard && Dashboard.processPluginConfigurationUpdateResult) {
                    try { Dashboard.processPluginConfigurationUpdateResult(); } catch (e) { }
                }
                return true;
            }, function (err) {
                return errorText(err).then(function (t) { setSaveStatus('Not saved: ' + t); return false; });
            });
        }

        function runNow() {
            save().then(function (ok) {
                if (!ok) return;
                postJson('SubRemover/Run').then(function (s) {
                    showStatus(el('srRunStatus'), s);
                    pollIfRunning({ State: 'InProgress' });
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Status', Text: 'Couldn\'t start: ' + t, State: 'Failed' }); });
                });
            });
        }

        // Step 1 on its own (Find subtitles' own run): its status line follows it while it goes.
        function findOnly() {
            save().then(function (ok) {
                if (!ok) return;
                postJson('SubTools/Finder/Run').then(function (r) {
                    showFindOnly(r);
                    pollFindOnly({ State: 'InProgress' });
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srFindOnlyStatus'), { Caption: 'Find subtitles', Text: 'Couldn\'t start: ' + t, State: 'Failed' }); });
                });
            });
        }

        function showFindOnly(r) {
            var box = el('srFindOnlyStatus');
            if (!box || !r || !r.Status) return;
            var text = r.Status.Text || '';
            if (r.Quota && r.Quota.Text) text += (text ? ' ' : '') + r.Quota.Text;
            showStatus(box, { Caption: 'Find subtitles', Text: text, State: r.Status.State });
        }

        function pollFindOnly(status) {
            clearTimeout(findTimer);
            if (hidden || !status || (status.State !== 'InProgress' && status.Text !== 'Stopping…')) return;
            findTimer = setTimeout(function () {
                getJson('SubTools/Finder/Status').then(function (r) {
                    showFindOnly(r);
                    refreshCounts();
                    pollFindOnly(r.Status);
                }, function () { pollFindOnly(status); });
            }, 4000);
        }

        function stopRun() {
            // Stops Find subtitles too when it was started on its own (Find subtitles only).
            postJson('SubTools/Finder/Stop').then(function (r) {
                if (r && r.Status && r.Status.Text === 'Stopping…') { showFindOnly(r); pollFindOnly(r.Status); }
            }, function () { });
            postJson('SubRemover/Stop').then(function (s) {
                showStatus(el('srRunStatus'), s);
                pollIfRunning({ State: 'InProgress' });
            }, function (err) {
                errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Status', Text: 'Couldn\'t stop: ' + t, State: 'Failed' }); });
            });
        }

        // A run turns "Re-check every video" off once it has acted on it: the tick here goes too.
        function showRecheck() {
            getJson('SubRemover/Page').then(function (p) {
                if (recheckTouched || !p.Values || values.ReprocessAll === p.Values.ReprocessAll) return;
                values.ReprocessAll = p.Values.ReprocessAll;
                if (redraw.ReprocessAll) redraw.ReprocessAll();
            }, function () { });
        }

        // While a run is going (or stopping), the status line follows it.
        function pollIfRunning(status) {
            clearTimeout(pollTimer);
            if (hidden || !status || (status.State !== 'InProgress' && status.Text !== 'Stopping…')) return;
            pollTimer = setTimeout(function () {
                getJson('SubRemover/Status').then(function (s) {
                    var box = el('srRunStatus');
                    if (box) showStatus(box, s);
                    refreshCounts();
                    if (s && s.State !== 'InProgress') showRecheck();
                    pollIfRunning(s);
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
            clearTimeout(findTimer);
            clearTimeout(adTimer);
            clearTimeout(timingTimer);
            clearTimeout(updateTimer);
            clearTimeout(countsTimer);
        });
    };
});
