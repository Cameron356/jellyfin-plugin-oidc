function linesToArray(value) {
  return (value || "")
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
}

function arrayToLines(value) {
  return (value || []).join("\n");
}

function escapeHtml(value) {
  return String(value || "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

export default function (view) {
  const q = (id) => view.querySelector("#" + id);
  const url = (path) => ApiClient.getUrl("sso/admin/" + path);

  const redirectUri = window.location.origin + "/sso/callback";
  q("redirect-uri").textContent = redirectUri;
  q("link-url").textContent = window.location.origin + "/sso/link";

  function updateSnippet() {
    const text = (q("buttonText").value || "Sign in with single sign-on").trim();
    q("branding-snippet").textContent =
      '<p><a href="/sso/start">' + escapeHtml(text) + "</a></p>";
  }

  function showStatus(message, isError) {
    const element = q("save-status");
    element.textContent = message || "";
    element.style.color = isError ? "#ff8b8b" : "";
  }

  function fill(config) {
    q("issuer").value = config.issuer || "";
    q("clientId").value = config.clientId || "";
    q("clientSecret").value = "";
    q("clearSecret").checked = false;
    q("scopes").value = config.scopes || "";
    q("usernameClaim").value = config.usernameClaim || "";
    q("groupsClaim").value = config.groupsClaim || "";
    q("allowedGroups").value = arrayToLines(config.allowedGroups);
    q("adminGroups").value = arrayToLines(config.adminGroups);
    q("buttonText").value = config.buttonText || "";
    q("allowCreate").checked = !!config.allowCreatingNewUsers;
    q("requireVerifiedEmail").checked = config.requireVerifiedEmail !== false;
    q("allowInsecureCookies").checked = !!config.allowInsecureCookies;
    q("publicBaseUrl").value = config.publicBaseUrl || "";
    q("secret-state").textContent = config.hasClientSecret
      ? "A client secret is stored. Leave the field blank to keep it."
      : "No client secret stored. Leave blank for a public client that uses PKCE only.";
    updateSnippet();
  }

  async function loadConfig() {
    try {
      const config = await ApiClient.getJSON(url("config"));
      fill(config);
    } catch (error) {
      showStatus("Could not load the settings: " + error, true);
    }
  }

  function collect() {
    return {
      issuer: q("issuer").value.trim(),
      clientId: q("clientId").value.trim(),
      clientSecret: q("clientSecret").value,
      clearClientSecret: q("clearSecret").checked,
      scopes: q("scopes").value.trim(),
      usernameClaim: q("usernameClaim").value.trim(),
      groupsClaim: q("groupsClaim").value.trim(),
      allowedGroups: linesToArray(q("allowedGroups").value),
      adminGroups: linesToArray(q("adminGroups").value),
      buttonText: q("buttonText").value.trim(),
      allowCreatingNewUsers: q("allowCreate").checked,
      requireVerifiedEmail: q("requireVerifiedEmail").checked,
      allowInsecureCookies: q("allowInsecureCookies").checked,
      publicBaseUrl: q("publicBaseUrl").value.trim(),
    };
  }

  async function loadAudit() {
    const body = q("audit-body");
    body.innerHTML = "";
    let entries = [];
    try {
      const data = await ApiClient.getJSON(url("audit"));
      entries = data.entries || [];
    } catch (error) {
      entries = [];
    }

    if (!entries.length) {
      const row = document.createElement("tr");
      const cell = document.createElement("td");
      cell.colSpan = 4;
      cell.textContent = "No activity yet.";
      row.appendChild(cell);
      body.appendChild(row);
      return;
    }

    entries.forEach((entry) => {
      const row = document.createElement("tr");
      const values = [
        new Date(entry.time).toLocaleString(),
        entry.event || "",
        entry.user || "",
        entry.detail || "",
      ];
      values.forEach((value) => {
        const cell = document.createElement("td");
        cell.textContent = value;
        row.appendChild(cell);
      });
      body.appendChild(row);
    });
  }

  q("buttonText").addEventListener("input", updateSnippet);
  q("refresh-audit").addEventListener("click", (event) => {
    event.preventDefault();
    loadAudit();
  });

  q("refresh-links").addEventListener("click", (event) => {
    event.preventDefault();
    loadLinks();
  });

  async function unlink(issuer, subject) {
    try {
      const response = await ApiClient.ajax({
        type: "POST",
        url: url("unlink"),
        data: JSON.stringify({ issuer: issuer, subject: subject }),
        contentType: "application/json",
      });
      const result = await response.json();
      if (!response.ok) {
        showLinksError(result.message || "Could not remove the link.");
        return;
      }

      await loadLinks();
      await loadAudit();
    } catch (error) {
      showLinksError("Could not remove the link: " + error);
    }
  }

  function showLinksError(message) {
    const box = q("links-error");
    box.hidden = !message;
    box.textContent = message || "";
  }

  async function loadLinks() {
    const body = q("links-body");
    body.innerHTML = "";
    showLinksError("");
    let links = [];
    try {
      const data = await ApiClient.getJSON(url("links"));
      links = data.links || [];
      if (data.loadError) showLinksError(data.loadError);
    } catch (error) {
      showLinksError("Could not load the linked accounts: " + error);
      return;
    }

    if (!links.length) {
      const row = document.createElement("tr");
      const cell = document.createElement("td");
      cell.colSpan = 5;
      cell.textContent = "No accounts are linked yet. The first sign-in makes the link.";
      row.appendChild(cell);
      body.appendChild(row);
      return;
    }

    links.forEach((link) => {
      const row = document.createElement("tr");
      const values = [
        link.username || "(deleted user)",
        link.issuer || "",
        link.subject || "",
        new Date(link.linkedAt).toLocaleString(),
      ];
      values.forEach((value, index) => {
        const cell = document.createElement("td");
        cell.textContent = value;
        if (index === 0 && !link.userExists) cell.style.color = "#ff8b8b";
        row.appendChild(cell);
      });

      const actions = document.createElement("td");
      const button = document.createElement("button");
      button.type = "button";
      button.className = "raised button-alt";
      button.textContent = "Unlink";
      button.addEventListener("click", () => {
        button.disabled = true;
        unlink(link.issuer, link.subject);
      });
      actions.appendChild(button);
      row.appendChild(actions);
      body.appendChild(row);
    });
  }

  q("oidc-form").addEventListener("submit", async (event) => {
    event.preventDefault();
    showStatus("Saving…", false);
    try {
      const response = await ApiClient.ajax({
        type: "POST",
        url: url("config"),
        data: JSON.stringify(collect()),
        contentType: "application/json",
      });
      const result = await response.json();
      if (!response.ok) {
        showStatus(result.message || "Could not save the settings.", true);
        return;
      }

      const warnings = result.warnings || [];
      showStatus(warnings.length ? "Saved. " + warnings.join(" ") : "Saved.", false);
      await loadConfig();
      await loadAudit();
    } catch (error) {
      showStatus("Could not save the settings: " + error, true);
    }
  });

  q("test").addEventListener("click", async (event) => {
    event.preventDefault();
    const box = q("test-result");
    box.hidden = false;
    box.textContent = "Contacting the provider…";

    try {
      const response = await ApiClient.ajax({
        type: "POST",
        url: url("test"),
        data: JSON.stringify({ issuer: q("issuer").value.trim() }),
        contentType: "application/json",
      });
      const result = await response.json();
      if (!result.ok) {
        box.textContent = "Failed: " + (result.error || "unknown error");
        return;
      }

      const lines = [
        "Discovery OK",
        "Issuer: " + (result.issuer || "(not advertised)"),
        "Authorize: " + (result.authorizationEndpoint || "(missing)"),
        "Token: " + (result.tokenEndpoint || "(missing)"),
        "JWKS: " + (result.jwksUri || "(missing)"),
        "Userinfo: " + (result.userinfoEndpoint || "(not offered)"),
      ];
      if (result.warning) {
        lines.push("Warning: " + result.warning);
      }
      box.textContent = lines.join("\n");
      box.style.whiteSpace = "pre-wrap";
    } catch (error) {
      box.textContent = "Failed: " + error;
    }
  });

  loadConfig();
  loadLinks();
  loadAudit();
}
