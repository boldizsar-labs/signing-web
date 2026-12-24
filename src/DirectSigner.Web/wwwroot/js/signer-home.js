(() => {
    const form = document.getElementById("signing-form");
    if (!form) return;

    const sessionId = form.dataset.sessionId;
    const pathBase = document.body.dataset.pathBase || "";
    const appUrl = path => `${pathBase}${path}`;
    const maxMb = Number(form.dataset.maxMb || "50");
    const maxFiles = Number(form.dataset.maxFiles || "20");
    const tokenInput = form.querySelector('input[name="__RequestVerificationToken"]');
    const antiForgery = tokenInput ? tokenInput.value : "";

    const dropzone = document.getElementById("dropzone");
    const filePicker = document.getElementById("file-picker");
    const fileList = document.getElementById("file-list");
    const errorBox = document.getElementById("upload-error-box");
    const submitBtn = document.getElementById("submit-btn");
    const cancelBtn = document.getElementById("cancel-draft-btn");
    const stampSection = document.getElementById("stamp-section");
    const asicSection = document.getElementById("asic-grouping-section");
    const clauseSection = document.getElementById("clause-section");
    const addClauseToggle = document.getElementById("add-clause-toggle");
    const clauseFields = document.getElementById("clause-fields");
    const visibleToggle = document.getElementById("visible-sig-toggle");
    const forecastBox = document.getElementById("approval-forecast");

    function showError(msg) {
        if (!msg) {
            errorBox.classList.add("ds-hidden");
            errorBox.textContent = "";
            return;
        }
        errorBox.textContent = msg;
        errorBox.classList.remove("ds-hidden");
    }

    function formatSize(bytes) {
        const mb = bytes / (1024 * 1024);
        if (mb >= 0.1) return mb.toFixed(2) + " MB";
        return Math.max(1, Math.round(bytes / 1024)) + " KB";
    }

    function getSelectedMode() {
        const checked = form.querySelector('input[name="SelectedMode"]:checked');
        return checked ? checked.value : "Seal";
    }

    function getAsicGrouping() {
        const checked = form.querySelector('input[name="AsicGrouping"]:checked');
        return checked ? checked.value : "SingleContainer";
    }

    function updateClauseFields() {
        if (!addClauseToggle || !clauseFields) {
            return;
        }
        const visible = addClauseToggle.checked;
        clauseFields.classList.toggle("ds-hidden", !visible);
        addClauseToggle.setAttribute("aria-expanded", visible ? "true" : "false");
    }

    function updateUiState() {
        const rows = Array.from(fileList.querySelectorAll(".ds-file-row"));
        const total = rows.length;
        const pdfCount = rows.filter(r => r.dataset.isPdf === "true").length;
        const nonPdfCount = total - pdfCount;
        const mode = getSelectedMode();

        cancelBtn.classList.toggle("ds-hidden", total === 0);
        const stampKey = (document.getElementById("selected-stamp-input")?.value || "").trim();

        // Update radio card highlights
        form.querySelectorAll(".js-mode-radio").forEach(r => {
            r.closest(".ds-radio-card")?.classList.toggle("selected", r.checked);
        });
        form.querySelectorAll(".js-asic-radio").forEach(r => {
            r.closest(".ds-radio-card")?.classList.toggle("selected", r.checked);
        });

        stampSection.classList.toggle("ds-hidden", mode !== "Seal");
        asicSection.classList.toggle("ds-hidden", nonPdfCount < 2);
        clauseSection.classList.toggle("ds-hidden", pdfCount === 0);
        updateClauseFields();

        if (visibleToggle) {
            visibleToggle.disabled = pdfCount === 0;
        }

        if (mode === "Personal" && total > 0) {
            const pdfSteps = pdfCount > 0 ? 1 : 0;
            const asicSteps = nonPdfCount === 0 ? 0 : (nonPdfCount === 1 || getAsicGrouping() === "SingleContainer" ? 1 : nonPdfCount);
            const totalLaunches = pdfSteps + asicSteps;
            forecastBox.innerHTML =
                `<strong>${dsT("Személyes aláírás jóváhagyása:")}</strong> ` +
                dsT("A helyi aláíró program <strong>{0} alkalommal</strong> fog elindulni", totalLaunches) +
                (pdfCount > 0 && nonPdfCount > 0 ? dsT(" (PDF-ek egy kötegben, nem-PDF fájlok külön lépésben)") : "") +
                dsT(". e-Szignó mTKSZ használata esetén a telefonján minden egyes dokumentumot / konténert külön jóvá kell hagynia.");
            forecastBox.classList.remove("ds-hidden");
        } else {
            forecastBox.classList.add("ds-hidden");
        }

        const hasValidStamp = mode !== "Seal" || stampKey.length > 0;
        submitBtn.textContent = dsT("Dokumentumok hitelesítése ({0} db)", total);
        submitBtn.disabled = total === 0 || !hasValidStamp;
    }

    async function uploadFiles(files) {
        showError("");
        const currentCount = fileList.querySelectorAll(".ds-file-row").length;
        if (currentCount + files.length > maxFiles) {
            showError(dsT("Egy menetben legfeljebb {0} fájl tölthető fel.", maxFiles));
            return;
        }

        for (const file of files) {
            if (file.size > maxMb * 1024 * 1024) {
                showError(dsT("A(z) „{0}” mérete meghaladja a(z) {1} MB korlátot.", file.name, maxMb));
                continue;
            }

            const placeholder = document.createElement("div");
            placeholder.className = "ds-file-row";
            placeholder.innerHTML = `<div class="ds-file-info"><span class="ds-spinner"></span><span class="ds-file-name"></span><span class="ds-file-meta"></span></div>`;
            placeholder.querySelector(".ds-file-meta").textContent = dsT("Feltöltés...");
            placeholder.querySelector(".ds-file-name").textContent = file.name;
            fileList.appendChild(placeholder);

            const body = new FormData();
            body.append("file", file);

            try {
                const resp = await fetch(appUrl(`/api/drafts/${sessionId}/files`), {
                    method: "POST",
                    headers: { "RequestVerificationToken": antiForgery },
                    body
                });
                const data = await resp.json();
                if (!resp.ok) {
                    placeholder.remove();
                    showError(data.error || dsT("Sikertelen feltöltés: {0}", file.name));
                    updateUiState();
                    continue;
                }

                placeholder.dataset.docId = data.id;
                placeholder.dataset.isPdf = data.isPdf ? "true" : "false";
                placeholder.innerHTML = "";

                const info = document.createElement("div");
                info.className = "ds-file-info";
                const badge = document.createElement("span");
                badge.className = `ds-badge ${data.isPdf ? "ds-badge-blue" : "ds-badge-gray"}`;
                badge.textContent = data.isPdf ? "PDF" : dsT("Egyéb");

                const nameSpan = document.createElement("span");
                nameSpan.className = "ds-file-name";
                nameSpan.textContent = data.fileName;

                const metaSpan = document.createElement("span");
                metaSpan.className = "ds-file-meta";
                metaSpan.textContent = formatSize(data.sizeBytes);

                info.append(badge, nameSpan, metaSpan);

                const delBtn = document.createElement("button");
                delBtn.type = "button";
                delBtn.className = "ds-btn ds-btn-secondary ds-btn-sm js-remove-file";
                delBtn.dataset.docId = data.id;
                delBtn.textContent = dsT("Eltávolítás");

                placeholder.append(info, delBtn);
                updateUiState();
            } catch {
                placeholder.remove();
                showError(dsT("Hálózati hiba a(z) „{0}” feltöltése közben.", file.name));
                updateUiState();
            }
        }
    }

    dropzone.addEventListener("click", () => filePicker.click());
    dropzone.addEventListener("keydown", e => {
        if (e.key === "Enter" || e.key === " ") {
            e.preventDefault();
            filePicker.click();
        }
    });

    filePicker.addEventListener("change", () => {
        if (filePicker.files.length > 0) {
            uploadFiles(Array.from(filePicker.files));
            filePicker.value = "";
        }
    });

    dropzone.addEventListener("dragover", e => {
        e.preventDefault();
        dropzone.classList.add("drag-over");
    });
    dropzone.addEventListener("dragleave", () => dropzone.classList.remove("drag-over"));
    dropzone.addEventListener("drop", e => {
        e.preventDefault();
        dropzone.classList.remove("drag-over");
        if (e.dataTransfer?.files?.length) {
            uploadFiles(Array.from(e.dataTransfer.files));
        }
    });

    fileList.addEventListener("click", async e => {
        const btn = e.target.closest(".js-remove-file");
        if (!btn) return;
        const docId = btn.dataset.docId;
        btn.disabled = true;
        const resp = await fetch(appUrl(`/api/drafts/${sessionId}/files/${docId}`), {
            method: "DELETE",
            headers: { "RequestVerificationToken": antiForgery }
        });
        if (resp.ok) {
            btn.closest(".ds-file-row")?.remove();
            updateUiState();
        } else {
            btn.disabled = false;
        }
    });

    cancelBtn.addEventListener("click", async () => {
        showError("");
        await fetch(appUrl(`/api/drafts/${sessionId}`), {
            method: "DELETE",
            headers: { "RequestVerificationToken": antiForgery }
        });
        fileList.innerHTML = "";
        form.reset();
        updateUiState();
    });

    form.querySelectorAll(".js-mode-radio, .js-asic-radio").forEach(r => {
        r.addEventListener("change", updateUiState);
    });

    addClauseToggle?.addEventListener("change", updateClauseFields);

    // Stamp dropdown logic
    const dropdown = document.getElementById("stamp-dropdown");
    if (dropdown) {
        const trigger = document.getElementById("stamp-trigger");
        const menu = document.getElementById("stamp-menu");
        const hiddenStamp = document.getElementById("selected-stamp-input");
        const labelEl = document.getElementById("stamp-trigger-label");
        const badgeEl = document.getElementById("stamp-trigger-badge");
        const searchEl = document.getElementById("stamp-search");

        trigger.addEventListener("click", () => {
            const isOpen = !menu.classList.contains("ds-hidden");
            menu.classList.toggle("ds-hidden", isOpen);
            trigger.setAttribute("aria-expanded", String(!isOpen));
        });

        document.addEventListener("click", e => {
            if (!dropdown.contains(e.target)) {
                menu.classList.add("ds-hidden");
                trigger.setAttribute("aria-expanded", "false");
            }
        });

        menu.querySelectorAll(".ds-stamp-option").forEach(opt => {
            opt.addEventListener("click", () => {
                if (opt.disabled) return;
                hiddenStamp.value = opt.dataset.key;
                labelEl.textContent = opt.dataset.label;
                badgeEl.innerHTML = "";
                const b = document.createElement("span");
                b.className = `ds-badge ${opt.dataset.badgeClass}`;
                b.textContent = opt.dataset.badgeText;
                badgeEl.appendChild(b);

                menu.querySelectorAll(".ds-stamp-option").forEach(o => o.classList.remove("selected"));
                opt.classList.add("selected");
                menu.classList.add("ds-hidden");
                trigger.setAttribute("aria-expanded", "false");
                updateUiState();
            });
        });

        if (searchEl) {
            searchEl.addEventListener("input", () => {
                const q = searchEl.value.trim().toLowerCase();
                menu.querySelectorAll(".ds-stamp-option").forEach(opt => {
                    const txt = (opt.dataset.label || "").toLowerCase();
                    opt.classList.toggle("ds-hidden", q.length > 0 && !txt.includes(q));
                });
            });
        }
    }

    updateUiState();
})();
