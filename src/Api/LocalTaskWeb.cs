using System.Security.Cryptography;

internal static class LocalTaskWeb
{
    internal static async Task Show(HttpContext context, CancellationToken token)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var response = context.Response;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'nonce-{nonce}'; " +
            $"style-src 'nonce-{nonce}'; connect-src 'self'; form-action 'none'; frame-ancestors 'none'; base-uri 'none'";
        response.ContentType = "text/html; charset=utf-8";
        await response.WriteAsync(Page.Replace("__NONCE__", nonce, StringComparison.Ordinal), token);
    }

    private const string Page = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>MultiTunnelDL · Web control</title>
        <style nonce="__NONCE__">
        :root{color-scheme:dark;font:16px system-ui;color:#f6efff;background:#14111c}
        *{box-sizing:border-box}
        body{margin:0;padding:clamp(1rem,4vw,3rem)}
        main{max-width:76rem;margin:auto}
        h1{font-size:clamp(1.7rem,5vw,2.8rem);color:#d7a5ff;margin-top:0}
        section,form{background:#201a2b;border:1px solid #3d3150;border-radius:.7rem;padding:1rem;margin-block:1rem}
        .actions{display:flex;align-items:end;gap:.65rem;flex-wrap:wrap}
        label{display:grid;gap:.3rem}
        button,input,select,textarea{font:inherit;color:inherit;background:#2d253b;border:1px solid #695685;border-radius:.38rem;padding:.55rem}
        button{cursor:pointer}
        button:hover:not(:disabled){border-color:#d7a5ff;box-shadow:0 0 .85rem #b879ff50}
        button:disabled{opacity:.55;cursor:default}
        button:focus-visible,input:focus-visible,select:focus-visible,textarea:focus-visible{outline:2px solid #d7a5ff;outline-offset:2px}
        .primary{background:#d7a5ff;color:#14111c;font-weight:650}
        .link{background:none;border:0;color:#e1b5ff;padding:.2rem;text-align:left}
        textarea{width:100%;min-height:5rem}
        .scroll{overflow:auto}
        table{width:100%;border-collapse:collapse}
        th,td{padding:.65rem;text-align:left;border-bottom:1px solid #3d3150}
        td:first-child,th:first-child{width:2rem}
        .muted{color:#c7b9d8}
        progress{display:block;width:8rem;accent-color:#d7a5ff}
        .metrics{display:grid;grid-template-columns:max-content minmax(0,1fr);gap:.5rem 1rem}
        .metrics dd{margin:0;overflow-wrap:anywhere}
        [hidden]{display:none!important}
        #status{min-height:1.4rem}
        </style>
        </head>
        <body>
        <main>
          <h1>MultiTunnelDL</h1>
          <form id="login" class="actions">
            <label>Local API token <input id="token" type="password" autocomplete="off" required></label>
            <button class="primary">Connect</button>
          </form>
          <p id="status" role="status"></p>
          <div id="queue" hidden>
            <div class="actions">
              <button id="logout">Sign out</button>
              <label><span>Refresh automatically</span><input type="checkbox" id="autoRefresh" checked></label>
            </div>
            <form id="add">
              <label>Download addresses <textarea id="urls" placeholder="One address per line" required></textarea></label>
              <button class="primary">Add paused</button>
            </form>
            <section>
              <div class="actions">
                <label>Status <select id="filter">
                  <option value="all">All</option><option value="waiting">Waiting</option><option value="running">Active</option>
                  <option value="paused">Paused</option><option value="finished">Finished</option><option value="failed">Error</option>
                  <option value="conflict">File conflict</option><option value="skipped">Skipped</option>
                </select></label>
                <label>Search <input id="search" type="search" maxlength="150" placeholder="Name, package or host"></label>
                <button id="refresh">Refresh</button><button id="start">Start queue</button>
                <button id="hold">Pause new starts</button><button id="pause">Pause selection</button>
                <button id="resume">Resume selection</button><button id="remove">Remove selection from list</button>
                <button id="pauseActive">Pause active tasks</button><button id="stopAfter">Stop after selection</button>
                <button id="clearStop">Remove stop marker</button>
              </div>
              <p id="queueStatus" class="muted"></p>
              <p id="selectedCount" class="muted"></p>
              <div class="scroll">
                <table>
                  <thead><tr><th><input id="all" type="checkbox" aria-label="Select all visible tasks"></th>
                    <th>Name</th><th>Status</th><th>Progress</th><th>Speed</th><th>Route</th></tr></thead>
                  <tbody id="jobs"></tbody>
                </table>
              </div>
            </section>
            <section id="details" hidden>
              <div class="actions">
                <h2 id="detailName" tabindex="-1"></h2>
                <button id="closeDetail">Close details</button><button id="refreshDetail">Refresh details</button>
              </div>
              <dl class="metrics" id="detailFields"></dl>
              <form id="taskLimit" class="actions">
                <label>Task limit (KiB/s) <input type="number" id="taskLimitValue" min="0" max="1000000" step="1" required></label>
                <button>Save limit</button>
              </form>
              <div id="conflict" class="actions" hidden>
                <button id="renameOutput">Save with a new file name</button><button id="skipOutput">Skip</button>
              </div>
            </section>
            <form id="globalLimit" class="actions">
              <label>Total download limit (KiB/s) <input type="number" id="globalLimitValue" min="0" max="1000000" step="1" required></label>
              <span class="muted">0 cancels the limit.</span><button>Save limit</button>
            </form>
          </div>
        </main>
        <script nonce="__NONCE__">
        "use strict";
        const el = id => document.getElementById(id);
        let credential = "", busy = false, jobs = [], detailId = null, originButton = null;
        const selection = new Set();
        const states = {waiting:"Waiting",running:"Active",paused:"Paused",finished:"Finished",failed:"Error",conflict:"File conflict",skipped:"Skipped"};
        const quantity = (value, scale, unit) => Number.isFinite(value) ?
          (value / scale).toLocaleString("de-DE",{maximumFractionDigits:1}) + " " + unit : "–";
        async function call(path, data, method = data === undefined ? "GET" : "POST") {
          const headers = { Authorization: "Bearer " + credential };
          if (data !== undefined) headers["Content-Type"] = "application/json";
          const response = await fetch("/api/v1/" + path, {headers, cache:"no-store", credentials:"omit",
            method,body:data === undefined ? undefined : JSON.stringify(data)});
          const body = await response.json();
          if (response.status === 401) disconnect();
          if (!response.ok) throw new Error(body.error || "The question failed.");
          return body;
        }
        async function load() {
          const [items, queue] = await Promise.all([call("tasks?status=" + encodeURIComponent(el("filter").value)),call("queue")]);
          jobs = items;
          renderRows();
          el("queueStatus").textContent = (queue.started ? "Queue started" : "New starts paused") +
            " · " + queue.active + " aktiv" + (queue.stopAfter ? " · Stop mark set" : "");
          el("clearStop").disabled = !queue.stopAfter;
        }
        function renderRows() {
          const query = el("search").value.trim().toLocaleLowerCase("de-DE");
          const visible = jobs.filter(job => !query || [job.name, job.package, job.host].some(field =>
            String(field ?? "").toLocaleLowerCase("de-DE").includes(query)));
          const rows = document.createDocumentFragment();
          const ids = new Set(visible.map(job => job.id));
          for (const id of selection) if (!ids.has(id)) selection.delete(id);
          const active = document.activeElement;
          let restoreFocus = null;
          for (const job of visible) {
            const row = rows.appendChild(document.createElement("tr"));
            const check = row.insertCell().appendChild(document.createElement("input"));
            check.type = "checkbox"; check.checked = selection.has(job.id); check.setAttribute("aria-label",job.name);
            check.dataset.id = job.id;
            check.addEventListener("change",() => {
              if (check.checked) selection.add(job.id); else selection.delete(job.id);
              updateSelection();
            });
            if (active?.dataset.id === job.id) restoreFocus = check;
            const link = row.insertCell().appendChild(document.createElement("button"));
            link.className = "link"; link.textContent = job.name; link.dataset.detail = job.id;
            if (active?.dataset.detail === job.id) restoreFocus = link;
            link.addEventListener("click",() => run(async () => {
              await showDetails(job.id);
              originButton = job.id;
              el("detailName").focus();
            }));
            row.insertCell().textContent = states[job.status] || job.status;
            const cell = row.insertCell();
            cell.textContent = quantity(job.bytes, 1048576, "MiB");
            if (job.total > 0) {
              const progress = cell.appendChild(document.createElement("progress"));
              progress.max = job.total; progress.value = Math.min(job.bytes,job.total); progress.setAttribute("aria-label","Progress");
            }
            row.insertCell().textContent = quantity(job.bytesPerSecond, 1024, "KiB/s");
            row.insertCell().textContent = job.route || "Automatic";
          }
          if (visible.length === 0) {
            const cell = rows.appendChild(document.createElement("tr")).insertCell();
            cell.colSpan = 6; cell.textContent = "No suitable orders.";
          }
          el("jobs").replaceChildren(rows);
          if (restoreFocus) restoreFocus.focus({preventScroll:true});
          updateSelection();
        }
        function updateSelection() {
          const count = el("jobs").querySelectorAll("input[data-id]").length;
          el("all").disabled = count === 0;
          el("all").checked = selection.size > 0 && selection.size === count;
          el("all").indeterminate = selection.size > 0 && selection.size < count;
          el("selectedCount").textContent = selection.size + " of " + count + " selected";
          for (const id of ["pause","resume","remove"]) el(id).disabled = selection.size === 0;
          el("stopAfter").disabled = selection.size !== 1;
        }
        async function showDetails(id) {
          const detail = await call("tasks/" + encodeURIComponent(id));
          detailId = id;
          el("detailName").textContent = detail.task.name;
          const fields = [
            ["Status", states[detail.task.status] || detail.task.status], ["Package", detail.task.package],
            ["Protocol", detail.task.protocol], ["Route", detail.task.route || "Automatic"],
            ["Loaded", quantity(detail.task.bytes, 1048576, "MiB")],
            ["Average", quantity(detail.averageRate, 1024, "KiB/s")],
            ["Remaining", detail.remaining], ["Zieldatei", detail.output || detail.pendingOutputName],
            ["Zielordner", detail.destination], ["Comments", detail.comment]
          ];
          const rows = document.createDocumentFragment();
          for (const [name, value] of fields) {
            if (!value) continue;
            rows.appendChild(document.createElement("dt")).textContent = name;
            rows.appendChild(document.createElement("dd")).textContent = value;
          }
          el("detailFields").replaceChildren(rows);
          el("taskLimitValue").value = detail.downloadLimitKiB;
          el("conflict").hidden = detail.task.status !== "conflict";
          el("details").hidden = false;
        }
        function disconnect() {
          credential = "";
          jobs = [];
          selection.clear();
          detailId = originButton = null;
          el("details").hidden = el("queue").hidden = true;
          el("login").hidden = false;
          el("jobs").replaceChildren();
          el("detailFields").replaceChildren();
          el("urls").value = el("search").value = "";
        }
        async function run(action) {
          if (busy || !credential) return;
          busy = true; el("status").textContent = "";
          try { await action(); } catch (error) { el("status").textContent = error.message; }
          finally { busy = false; }
        }
        el("login").addEventListener("submit",event => {
          event.preventDefault(); if (busy) return;
          credential = el("token").value.trim(); el("token").value = "";
          run(async () => {
            try {
              await load();
              const limits = await call("limits");
              el("globalLimitValue").value = limits.downloadLimitKiB;
              el("login").hidden = true; el("queue").hidden = false;
            }
            catch (error) { disconnect(); throw error; }
          });
        });
        el("logout").addEventListener("click",() => {
          if (busy) return;
          disconnect(); el("status").textContent = ""; el("token").focus();
        });
        el("filter").addEventListener("change",() => run(load));
        el("search").addEventListener("input",renderRows);
        el("refresh").addEventListener("click",() => run(load));
        setInterval(() => { if (!document.hidden && el("autoRefresh").checked) run(load); }, 4000);
        el("all").addEventListener("change",() => {
          for (const box of el("jobs").querySelectorAll("input[data-id]")) {
            box.checked = el("all").checked;
            if (box.checked) selection.add(box.dataset.id); else selection.delete(box.dataset.id);
          }
          updateSelection();
        });
        for (const [id,start] of [["start",true],["hold",false]])
          el(id).addEventListener("click",() => run(async () => { await call("queue",{start}); await load(); }));
        el("pauseActive").addEventListener("click",() => run(async () => {
          await call("queue",{action:"pause-active"}); await load();
        }));
        el("stopAfter").addEventListener("click",() => run(async () => {
          const [id] = selection;
          if (!id || selection.size !== 1) return;
          await call("queue",{action:"stop-after",stopAfter:id}); await load();
        }));
        el("clearStop").addEventListener("click",() => run(async () => {
          await call("queue",{action:"stop-after",stopAfter:"off"}); await load();
        }));
        for (const action of ["pause","resume","remove"])
          el(action).addEventListener("click",() => run(async () => {
            if (!selection.size) throw new Error("Select orders first.");
            if (action === "remove" && !confirm("Remove selected orders from the list?")) return;
            const result = await call("actions",{action,ids:[...selection]});
            await load();
            el("status").textContent = result.changed + " applied · " + result.skipped.length + " skipped" +
              (result.skipped.length === 1 ? " · " + result.skipped[0].reason : "");
          }));
        el("closeDetail").addEventListener("click",() => {
          el("details").hidden = true; detailId = null;
          for (const button of el("jobs").querySelectorAll("button[data-detail]")) {
            if (button.dataset.detail === originButton) { button.focus(); break; }
          }
        });
        el("refreshDetail").addEventListener("click",() => run(async () => {
          if (detailId) await showDetails(detailId);
        }));
        for (const [id,action] of [["renameOutput","rename"],["skipOutput","skip"]])
          el(id).addEventListener("click",() => run(async () => {
            if (!detailId) return;
            await call("tasks/" + encodeURIComponent(detailId) + "/conflict",{action});
            await showDetails(detailId); await load();
          }));
        for (const [form,input,path] of [
          ["globalLimit","globalLimitValue",() => "limits"],
          ["taskLimit","taskLimitValue",() => detailId && "tasks/" + encodeURIComponent(detailId) + "/limits"]
        ]) el(form).addEventListener("submit",event => {
          event.preventDefault();
          run(async () => {
            const destination = path();
            if (!destination) return;
            await call(destination,{downloadLimitKiB:el(input).valueAsNumber},"PATCH");
            el("status").textContent = "Limit stored.";
          });
        });
        el("add").addEventListener("submit",event => {
          event.preventDefault();
          run(async () => {
            const urls = el("urls").value.split(/\r?\n/).map(value => value.trim()).filter(Boolean);
            await call("tasks",{urls}); el("urls").value = ""; await load();
            el("status").textContent = "Added tasks in paused state.";
          });
        });
        </script>
        </body>
        </html>
        """;
}
