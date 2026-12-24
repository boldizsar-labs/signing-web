(() => {
    const root = document.getElementById("wait-root");
    if (!root) return;

    const sessionId = root.dataset.sessionId;
    const pathBase = document.body.dataset.pathBase || "";
    const appUrl = path => `${pathBase}${path}`;
    const isTest = root.dataset.isTest === "true";
    const tokenInput = root.querySelector('input[name="__RequestVerificationToken"]');
    const antiForgery = tokenInput ? tokenInput.value : "";

    const banner = document.getElementById("wait-status-banner");
    const approvalPanel = document.getElementById("approval-panel");
    const stepIndicator = document.getElementById("step-indicator");
    const launchBtn = document.getElementById("launch-signer-btn");
    const renewBtn = document.getElementById("renew-token-btn");
    const tokenWarning = document.getElementById("token-missing-warning");
    const delayedActions = document.getElementById("delayed-actions");
    const testDoneActions = document.getElementById("test-done-actions");
    const docList = document.getElementById("wait-doc-list");

    let active = true;

    function statusLabel(st) {
        switch (st) {
            case "Done": return ["ds-badge-green", dsT("Kész")];
            case "Failed": return ["ds-badge-red", dsT("Sikertelen")];
            case "Running": return ["ds-badge-blue", dsT("Aláírás alatt")];
            case "Queued": return ["ds-badge-amber", dsT("Várakozik")];
            case "Cancelled": return ["ds-badge-gray", dsT("Megszakítva")];
            default: return ["ds-badge-gray", dsT("Függőben")];
        }
    }

    async function cancelSession() {
        active = false;
        await fetch(appUrl(`/api/sessions/${sessionId}/cancel`), {
            method: "POST",
            headers: { "RequestVerificationToken": antiForgery }
        });
        window.location.href = isTest ? appUrl("/Help") : appUrl("/");
    }

    document.getElementById("cancel-session-btn")?.addEventListener("click", cancelSession);
    document.getElementById("cancel-session-alt-btn")?.addEventListener("click", cancelSession);

    renewBtn?.addEventListener("click", async () => {
        const subId = renewBtn.dataset.submissionId;
        if (!subId) return;
        renewBtn.disabled = true;
        try {
            const resp = await fetch(appUrl(`/api/sessions/${sessionId}/renew-token/${subId}`), {
                method: "POST",
                headers: { "RequestVerificationToken": antiForgery }
            });
            if (resp.ok) {
                await pollOnce(0);
            }
        } finally {
            renewBtn.disabled = false;
        }
    });

    async function pollOnce(waitSec) {
        const resp = await fetch(appUrl(`/api/sessions/${sessionId}/status?wait=${waitSec}`), { cache: "no-store" });
        if (!resp.ok) return null;
        const data = await resp.json();

        docList.innerHTML = "";
        for (const doc of data.documents) {
            const [badgeCls, badgeTxt] = statusLabel(doc.status);
            const row = document.createElement("div");
            row.className = "ds-file-row";

            const info = document.createElement("div");
            info.className = "ds-file-info";
            const nameSpan = document.createElement("span");
            nameSpan.className = "ds-file-name";
            nameSpan.textContent = doc.name + (doc.error ? ` – ${doc.error}` : "");
            info.appendChild(nameSpan);

            const badge = document.createElement("span");
            badge.className = `ds-badge ${badgeCls}`;
            badge.textContent = badgeTxt;

            row.append(info, badge);
            docList.appendChild(row);
        }

        if (data.isFinished) {
            active = false;
            if (data.status === "Cancelled") {
                window.location.href = isTest ? appUrl("/Help") : appUrl("/");
                return data;
            }
            if (isTest) {
                approvalPanel.classList.add("ds-hidden");
                testDoneActions.classList.remove("ds-hidden");
                banner.className = data.status === "Completed" ? "ds-alert ds-alert-success" : "ds-alert ds-alert-danger";
                banner.textContent = data.status === "Completed"
                    ? dsT("Sikeres próba! A helyi aláíró program és a tanúsítvány megfelelően működik.")
                    : (data.errorMessage || dsT("A próba sikertelen volt."));
                return data;
            }
            window.location.href = appUrl(`/Sessions/Result/${sessionId}`);
            return data;
        }

        if (data.activeSubmission) {
            approvalPanel.classList.remove("ds-hidden");
            delayedActions.classList.add("ds-hidden");
            stepIndicator.textContent = `${data.currentStep} / ${data.totalSteps}`;
            renewBtn.dataset.submissionId = data.activeSubmission.id;

            if (data.activeSubmission.launchUrl) {
                launchBtn.href = data.activeSubmission.launchUrl;
                launchBtn.classList.remove("ds-hidden");
                tokenWarning.classList.add("ds-hidden");
            } else {
                launchBtn.classList.add("ds-hidden");
                tokenWarning.classList.remove("ds-hidden");
            }

            banner.className = "ds-alert ds-alert-info";
            banner.textContent = data.activeSubmission.launchUrl
                ? dsT("Az aláírás még nem indult el ({0} / {1}. lépés). Kattintson az „Aláírás indítása” gombra a helyi aláíró program megnyitásához.",
                    data.currentStep, data.totalSteps)
                : dsT("Az aláírási link lejárt vagy nem elérhető. Kérjen új linket a „Link újrakérése” gombbal.");
        } else if (data.isDelayed) {
            approvalPanel.classList.add("ds-hidden");
            delayedActions.classList.remove("ds-hidden");
            banner.className = "ds-alert ds-alert-warning";
            banner.textContent = dsT("Az időbélyeg- vagy visszavonási szolgáltatás jelenleg késik. A hitelesítés a háttérben befejeződik, és az Előzmények menüpontban lesz letölthető.");
        } else {
            approvalPanel.classList.add("ds-hidden");
            delayedActions.classList.add("ds-hidden");
            banner.className = "ds-alert ds-alert-info";
            banner.innerHTML = `<span class="ds-spinner" style="vertical-align: middle; margin-right: 8px;"></span> `;
            banner.append(dsT("Feldolgozás alatt, kérjük várjon..."));
        }

        return data;
    }

    async function loop() {
        while (active) {
            try {
                await pollOnce(25);
            } catch {
                await new Promise(r => setTimeout(r, 3000));
            }
        }
    }

    if (!["Completed", "PartiallyCompleted", "Failed", "Cancelled"].includes(root.dataset.status || "")) {
        loop();
    }
})();
