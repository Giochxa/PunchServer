// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.

(function () {
    const themeToggle = document.getElementById('themeToggle');
    const themeIcon = themeToggle?.querySelector('.theme-toggle-icon');
    const themeText = themeToggle?.querySelector('.theme-toggle-text');
    const darkLabel = themeToggle?.dataset.darkLabel || 'Dark';
    const lightLabel = themeToggle?.dataset.lightLabel || 'Light';

    function setTheme(theme) {
        const isDark = theme === 'dark';
        document.documentElement.setAttribute('data-theme', theme);
        localStorage.setItem('punchServerTheme', theme);

        if (themeIcon) themeIcon.textContent = isDark ? '☀' : '☾';
        if (themeText) themeText.textContent = isDark ? lightLabel : darkLabel;
        if (themeToggle) {
            themeToggle.classList.toggle('btn-outline-light', isDark);
            themeToggle.classList.toggle('btn-outline-secondary', !isDark);
            themeToggle.setAttribute('aria-pressed', isDark.toString());
        }
    }

    const currentTheme = document.documentElement.getAttribute('data-theme') || 'light';
    setTheme(currentTheme);

    themeToggle?.addEventListener('click', function () {
        const nextTheme = document.documentElement.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
        setTheme(nextTheme);
    });
})();

(function () {
    function storageKey(form, suffix) {
        const path = window.location.pathname.replace(/\/+/g, '/').toLowerCase();
        const id = form.id || form.getAttribute('data-filter-memory') || form.getAttribute('data-saved-views') || 'form';
        return `punchServer:${suffix}:${path}:${id}`;
    }

    function getFormData(form) {
        const data = {};
        new FormData(form).forEach((value, key) => {
            if (data[key] === undefined) {
                data[key] = value;
            } else if (Array.isArray(data[key])) {
                data[key].push(value);
            } else {
                data[key] = [data[key], value];
            }
        });
        return data;
    }

    function applyFormData(form, data) {
        Object.entries(data || {}).forEach(([key, value]) => {
            const values = Array.isArray(value) ? value.map(String) : [String(value)];
            form.querySelectorAll(`[name="${CSS.escape(key)}"]`).forEach(field => {
                if (field.type === 'checkbox' || field.type === 'radio') {
                    field.checked = values.includes(field.value);
                } else {
                    field.value = values[0] || '';
                    if (window.jQuery && window.jQuery(field).data('select2')) {
                        window.jQuery(field).trigger('change.select2');
                    } else {
                        field.dispatchEvent(new Event('change', { bubbles: true }));
                    }
                }
            });
        });
    }

    document.querySelectorAll('form[data-filter-memory]').forEach(form => {
        const key = storageKey(form, 'filters');
        if (!window.location.search) {
            try {
                const saved = JSON.parse(localStorage.getItem(key) || 'null');
                if (saved) {
                    applyFormData(form, saved);
                    if (form.dataset.filterAutoSubmit === 'true') {
                        window.setTimeout(() => form.requestSubmit(), 0);
                    }
                }
            } catch { }
        }

        form.addEventListener('submit', () => {
            localStorage.setItem(key, JSON.stringify(getFormData(form)));
        });

        form.querySelectorAll('a[href]').forEach(link => {
            if ((link.textContent || '').trim().toLowerCase() === 'reset') {
                link.addEventListener('click', () => localStorage.removeItem(key));
            }
        });
    });

    document.querySelectorAll('form[data-saved-views]').forEach(form => {
        const key = storageKey(form, 'savedViews');
        const labels = window.punchServerUi || {};
        const bar = document.createElement('div');
        bar.className = 'ps-saved-view-bar no-print';
        if ((form.dataset.savedViews || '').toLowerCase().includes('calendar')) {
            bar.classList.add('is-compact');
        }
        bar.innerHTML = `
            <select class="form-select form-select-sm" data-saved-view-select>
                <option value="">${labels.savedViews || 'Saved views'}</option>
            </select>
            <button type="button" class="btn btn-sm btn-outline-secondary" data-saved-view-save>${labels.saveView || 'Save view'}</button>
            <button type="button" class="btn btn-sm btn-outline-danger" data-saved-view-delete>${labels.deleteView || 'Delete'}</button>`;
        form.parentNode?.insertBefore(bar, form);

        const select = bar.querySelector('[data-saved-view-select]');
        const saveButton = bar.querySelector('[data-saved-view-save]');
        const deleteButton = bar.querySelector('[data-saved-view-delete]');

        function loadViews() {
            try { return JSON.parse(localStorage.getItem(key) || '{}') || {}; } catch { return {}; }
        }

        function renderViews(selectedName) {
            const views = loadViews();
            select.innerHTML = `<option value="">${labels.savedViews || 'Saved views'}</option>`;
            Object.keys(views).sort().forEach(name => {
                const option = document.createElement('option');
                option.value = name;
                option.textContent = name;
                option.selected = name === selectedName;
                select.appendChild(option);
            });
        }

        select.addEventListener('change', () => {
            const views = loadViews();
            if (select.value && views[select.value]) {
                applyFormData(form, views[select.value]);
            }
        });

        saveButton.addEventListener('click', () => {
            const name = window.prompt(labels.savedViewName || 'Saved view name');
            if (!name) return;
            const views = loadViews();
            views[name.trim()] = getFormData(form);
            localStorage.setItem(key, JSON.stringify(views));
            renderViews(name.trim());
        });

        deleteButton.addEventListener('click', () => {
            if (!select.value) return;
            const views = loadViews();
            delete views[select.value];
            localStorage.setItem(key, JSON.stringify(views));
            renderViews('');
        });

        renderViews('');
    });

    document.querySelectorAll('[data-notification-center]').forEach(center => {
        const signature = center.dataset.notificationSignature || '';
        const scope = center.dataset.notificationScope || '';
        const viewUrl = center.dataset.notificationViewUrl || '';
        const badge = center.querySelector('[data-notification-badge]');
        const token = document.querySelector('meta[name="request-verification-token"]')?.content || '';
        let saved = false;

        center.addEventListener('shown.bs.dropdown', () => {
            if (!signature || !scope || !viewUrl || saved) return;
            const body = new URLSearchParams();
            body.set('scope', scope);
            body.set('signature', signature);

            fetch(viewUrl, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8',
                    'RequestVerificationToken': token
                },
                body: body.toString()
            }).then(response => {
                if (!response.ok) return;
                saved = true;
                badge?.classList.add('d-none');
            }).catch(() => {
                // Notification viewing is cosmetic; keep the page usable if the request fails.
            });
        });
    });
})();

(function () {
    if (!('serviceWorker' in navigator)) return;

    window.addEventListener('load', () => {
        navigator.serviceWorker.register('/service-worker.js').catch(() => {
            // Installing the app should never block normal page use.
        });
    });
})();

(function () {
    const button = document.getElementById('backToTop');
    if (!button) return;

    function syncPosition() {
        const viewport = window.visualViewport;
        const viewportLeft = window.scrollX + (viewport?.offsetLeft || 0);
        const viewportTop = window.scrollY + (viewport?.offsetTop || 0);
        const viewportWidth = viewport?.width || window.innerWidth;
        const viewportHeight = viewport?.height || window.innerHeight;
        const margin = 14;

        button.style.left = `${viewportLeft + viewportWidth - button.offsetWidth - margin}px`;
        button.style.top = `${viewportTop + viewportHeight - button.offsetHeight - margin}px`;
    }

    function syncVisibility() {
        button.classList.toggle('is-visible', window.scrollY > 40);
    }

    function syncButton() {
        syncPosition();
        syncVisibility();
    }

    window.addEventListener('scroll', syncButton, { passive: true });
    window.addEventListener('resize', syncButton);
    window.visualViewport?.addEventListener('scroll', syncButton, { passive: true });
    window.visualViewport?.addEventListener('resize', syncButton);
    button.addEventListener('click', () => {
        window.scrollTo({ top: 0, behavior: 'smooth' });
    });

    syncButton();
})();

(function () {
    function getBaseTextareaHeight(textarea) {
        if (textarea.dataset.baseHeight) {
            return Number(textarea.dataset.baseHeight);
        }

        const currentValue = textarea.value;
        textarea.value = '';
        textarea.style.height = '';
        const baseHeight = textarea.offsetHeight;
        textarea.value = currentValue;
        textarea.dataset.baseHeight = baseHeight.toString();
        return baseHeight;
    }

    function resizeTextarea(textarea) {
        const baseHeight = getBaseTextareaHeight(textarea);
        textarea.style.height = `${baseHeight}px`;
        if (textarea.scrollHeight > baseHeight) {
            textarea.style.height = `${textarea.scrollHeight}px`;
        }
    }

    document.querySelectorAll('.auto-grow-textarea').forEach(textarea => {
        resizeTextarea(textarea);
        textarea.addEventListener('input', () => resizeTextarea(textarea));
    });

    function formatGeorgianMobile(value) {
        let digits = (value || '').replace(/\D/g, '');

        if (digits.startsWith('995')) {
            digits = digits.slice(3);
        }

        if (digits.startsWith('0')) {
            digits = digits.slice(1);
        }

        digits = digits.slice(0, 9);

        if (!digits) return '';
        if (!digits.startsWith('5')) return digits;

        const parts = [
            digits.slice(0, 3),
            digits.slice(3, 5),
            digits.slice(5, 7),
            digits.slice(7, 9)
        ].filter(Boolean);

        return `+995 ${parts.join(' ')}`;
    }

    document.querySelectorAll('.georgian-mobile-input').forEach(input => {
        input.value = formatGeorgianMobile(input.value);

        input.addEventListener('input', () => {
            input.value = formatGeorgianMobile(input.value);
        });

        input.addEventListener('blur', () => {
            input.value = formatGeorgianMobile(input.value);
        });
    });

    function syncPersonalIdState(input) {
        const digitCount = (input.value || '').replace(/\D/g, '').length;
        input.classList.toggle('personal-id-invalid', digitCount !== 11);
    }

    document.querySelectorAll('.personal-id-input').forEach(input => {
        syncPersonalIdState(input);
        input.addEventListener('input', () => syncPersonalIdState(input));
        input.addEventListener('blur', () => syncPersonalIdState(input));
    });
})();
