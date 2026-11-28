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

function updateLoginButtonStatus(config) {
  const element = document.getElementById("login-button-status");
  if (!element) return;
  const on = !!config.showLoginButton;
  let message;
  if (!on) {
    message = "Off. The login page keeps its normal Jellyfin buttons.";
  } else if (config.fileTransformationDetected && config.loginButtonRegistered) {
    message = "File Transformation detected: the button is added to the login page.";
  } else if (config.fileTransformationDetected) {
    message = "File Transformation detected, but the injection is not active yet. Save again or restart Jellyfin.";
  } else {
    message = "File Transformation was not found, so the button is not added. Install it and restart Jellyfin, or add the script tag below to web/index.html.";
  }
  element.textContent = message;
  element.style.color = on && !config.loginButtonRegistered ? "#ffa94d" : "";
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
    q("script-snippet").textContent = '<script src="/sso/login.js" defer></script>';
  }

  function showStatus(message, isError) {
    const element = q("save-status");
    element.textContent = message || "";
    element.style.color = isError ? "#ff8b8b" : "";
  }

  let allowCreating = false;

  function toggleModeWarning() {
    const unsafe = q("firstSignInMode").value === "trust-username";
    q("mode-warning").hidden = !unsafe;
    q("trust-confirm-container").hidden = !unsafe;
    if (!unsafe) q("trustConfirm").value = "";
    q("mode-description").textContent = unsafe
      ? "The username claim finds the Jellyfin account on the first sign-in. Every unlinked account is claimable by name."
      : "An identity with no link is not signed in. It waits for you to choose the Jellyfin account.";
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
    q("showLoginButton").checked = !!config.showLoginButton;
    updateLoginButtonStatus(config);
    q("firstSignInMode").value = config.firstSignInMode === "trust-username" ? "trust-username" : "admin-approval";
    q("trustConfirm").value = "";
    q("allowCreate").checked = !!config.allowCreatingNewUsers;
    allowCreating = !!config.allowCreatingNewUsers;
    q("requireVerifiedEmail").checked = config.requireVerifiedEmail !== false;
    q("allowInsecureCookies").checked = !!config.allowInsecureCookies;
    q("publicBaseUrl").value = config.publicBaseUrl || "";
    q("secret-state").textContent = config.hasClientSecret
      ? "A client secret is stored. Leave the field blank to keep it."
      : "No client secret stored. Leave blank for a public client that uses PKCE only.";
    toggleModeWarning();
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
      showLoginButton: q("showLoginButton").checked,
      firstSignInMode: q("firstSignInMode").value,
      confirmUnsafeFirstSignIn:
        q("firstSignInMode").value === "trust-username" && q("trustConfirm").value.trim() === "I understand",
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

  let users = [];

  async function loadUsers() {
    try {
      const data = await ApiClient.getJSON(url("users"));
      users = data.users || [];
    } catch (error) {
      users = [];
    }

    const select = q("link-user");
    select.innerHTML = "";
    users.forEach((user) => {
      const option = document.createElement("option");
      option.value = user.id;
      option.textContent = user.username + userFlags(user);
      select.appendChild(option);
    });
    toggleLinkAdminConfirm();
  }

  function selectedLinkUser() {
    const select = q("link-user");
    return users.find((user) => String(user.id) === String(select.value));
  }

  function toggleLinkAdminConfirm() {
    const user = selectedLinkUser();
    const administrator = !!user && user.isAdministrator;
    q("link-admin-confirm-container").hidden = !administrator;
    q("link-admin-name").textContent = administrator ? user.username : "";
    if (!administrator) q("link-admin-confirm").value = "";
  }

  function userFlags(user) {
    const flags = [];
    if (user.isAdministrator) flags.push("administrator");
    if (user.isDisabled) flags.push("disabled");
    return flags.length ? " (" + flags.join(", ") + ")" : "";
  }

  function showPendingError(message) {
    const box = q("pending-error");
    box.hidden = !message;
    box.textContent = message || "";
  }

  async function pendingAction(path, body) {
    try {
      const response = await ApiClient.ajax({
        type: "POST",
        url: url(path),
        data: JSON.stringify(body),
        contentType: "application/json",
      });
      const result = await response.json().catch(() => ({}));
      if (!response.ok) {
        showPendingError(result.message || "The request could not be completed.");
        return false;
      }

      showPendingError("");
      await loadPending();
      await loadLinks();
      await loadAudit();
      return true;
    } catch (error) {
      showPendingError("Could not reach the server: " + error);
      return false;
    }
  }

  async function loadPending() {
    const body = q("pending-body");
    body.innerHTML = "";
    showPendingError("");
    let entries = [];
    try {
      const data = await ApiClient.getJSON(url("pending"));
      entries = data.pending || [];
    } catch (error) {
      showPendingError("Could not load the pending requests: " + error);
      return;
    }

    if (!entries.length) {
      const row = document.createElement("tr");
      const cell = document.createElement("td");
      cell.colSpan = 6;
      cell.textContent = "No requests are waiting.";
      row.appendChild(cell);
      body.appendChild(row);
      return;
    }

    entries.forEach((entry) => {
      const row = document.createElement("tr");

      const time = document.createElement("td");
      time.textContent = new Date(entry.createdAt).toLocaleString();
      row.appendChild(time);

      const account = document.createElement("td");
      account.textContent = entry.username || "(no username)";
      if (entry.email) {
        const email = document.createElement("div");
        email.className = "fieldDescription";
        email.textContent = entry.email + (entry.emailVerified === true ? " (verified)" : "");
        account.appendChild(email);
      }
      if (entry.suggestedUserIsAdministrator) {
        const warning = document.createElement("div");
        warning.className = "fieldDescription";
        warning.style.color = "#ff8b8b";
        warning.textContent = "The name matches an administrator account.";
        account.appendChild(warning);
      }
      if (entry.suggestedUserIsLinkedToOtherSubject) {
        const warning = document.createElement("div");
        warning.className = "fieldDescription";
        warning.style.color = "#ff8b8b";
        warning.textContent =
          "The matching account is already linked to a different subject: "
          + (entry.suggestedUserLinkedSubject || "(unknown)")
          + ". Approving it for that account will be refused.";
        account.appendChild(warning);
      }
      row.appendChild(account);

      const subject = document.createElement("td");
      subject.style.fontFamily = "monospace";
      subject.style.wordBreak = "break-all";
      subject.textContent = entry.subject || "(no subject)";
      row.appendChild(subject);

      const groups = document.createElement("td");
      groups.textContent = (entry.groups || []).join(", ");
      row.appendChild(groups);

      const chooser = document.createElement("td");
      const select = document.createElement("select");
      select.className = "emby-select";
      users.forEach((user) => {
        const option = document.createElement("option");
        option.value = user.id;
        option.textContent = user.username + userFlags(user);
        if (entry.suggestedUserId === user.id) option.selected = true;
        select.appendChild(option);
      });
      if (allowCreating && entry.username) {
        const create = document.createElement("option");
        create.value = "__create__";
        create.textContent = 'Create user "' + entry.username + '"';
        select.appendChild(create);
      }
      chooser.appendChild(select);

      const adminNote = document.createElement("div");
      adminNote.className = "fieldDescription";
      adminNote.style.color = "#ff8b8b";
      adminNote.textContent =
        "This account is an administrator. Approval is refused unless the request's provider groups include an administrator group.";
      const updateAdminNote = () => {
        const chosen = users.find((user) => String(user.id) === String(select.value));
        adminNote.hidden = !(chosen && chosen.isAdministrator);
      };
      select.addEventListener("change", updateAdminNote);
      updateAdminNote();
      chooser.appendChild(adminNote);
      row.appendChild(chooser);

      const actions = document.createElement("td");
      const approve = document.createElement("button");
      approve.type = "button";
      approve.className = "raised button-submit";
      approve.textContent = "Approve";
      const reject = document.createElement("button");
      reject.type = "button";
      reject.className = "raised button-alt";
      reject.textContent = "Reject";
      reject.style.marginLeft = ".5em";

      approve.addEventListener("click", async () => {
        const chosen = select.value === "__create__"
          ? null
          : users.find((user) => String(user.id) === String(select.value));
        const target = select.value === "__create__"
          ? 'new user "' + (entry.username || "(no username)") + '"'
          : chosen ? chosen.username : "the selected account";
        const lines = [
          "Approve this sign-in?",
          "",
          "Provider account: " + (entry.username || "(no username)")
            + (entry.email ? " <" + entry.email + ">" : ""),
          "Subject: " + (entry.subject || "(no subject)"),
          "Jellyfin user: " + target,
          "",
          "The subject is the immutable provider identifier. Check that it belongs to this person before approving.",
        ];
        if (entry.suggestedUserIsLinkedToOtherSubject
          && entry.suggestedUserId
          && String(entry.suggestedUserId) === String(select.value)) {
          lines.push("");
          lines.push(
            "Warning: this Jellyfin account is already linked to a different subject ("
            + (entry.suggestedUserLinkedSubject || "(unknown)")
            + "). The server will refuse the approval."
          );
        }
        if (!window.confirm(lines.join("\n"))) return;

        approve.disabled = true;
        reject.disabled = true;
        const body = select.value === "__create__"
          ? { id: entry.id, createUser: true }
          : { id: entry.id, userId: select.value };
        if (!(await pendingAction("pending/approve", body))) {
          approve.disabled = false;
          reject.disabled = false;
        }
      });
      reject.addEventListener("click", async () => {
        approve.disabled = true;
        reject.disabled = true;
        if (!(await pendingAction("pending/reject", { id: entry.id }))) {
          approve.disabled = false;
          reject.disabled = false;
        }
      });

      actions.appendChild(approve);
      actions.appendChild(reject);
      row.appendChild(actions);
      body.appendChild(row);
    });
  }

  q("buttonText").addEventListener("input", updateSnippet);
  q("firstSignInMode").addEventListener("change", toggleModeWarning);
  q("link-user").addEventListener("change", toggleLinkAdminConfirm);
  q("allowCreate").addEventListener("change", () => {
    allowCreating = q("allowCreate").checked;
  });
  q("refresh-audit").addEventListener("click", (event) => {
    event.preventDefault();
    loadAudit();
  });
  q("refresh-pending").addEventListener("click", (event) => {
    event.preventDefault();
    loadPending();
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
    if (q("firstSignInMode").value === "trust-username" && q("trustConfirm").value.trim() !== "I understand") {
      showStatus("Type I understand to save the trust-username mode.", true);
      return;
    }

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
        "Claims: " + ((result.claimsSupported || []).length ? result.claimsSupported.join(", ") : "(not advertised)"),
        "Advertises email_verified: " + (result.advertisesEmailVerified ? "yes" : "no"),
      ];
      if (result.emailVerifiedHint) {
        lines.push("Hint: " + result.emailVerifiedHint);
      } else if (!result.advertisesEmailVerified) {
        lines.push("Note: if the provider never sends email_verified, turn off \"Require a verified e-mail address\".");
      }
      if (result.warning) {
        lines.push("Warning: " + result.warning);
      }
      box.textContent = lines.join("\n");
      box.style.whiteSpace = "pre-wrap";
    } catch (error) {
      box.textContent = "Failed: " + error;
    }
  });

  q("add-link").addEventListener("click", async (event) => {
    event.preventDefault();
    const status = q("link-status");
    status.style.color = "";
    const userId = q("link-user").value;
    if (!q("link-subject").value.trim() || !userId) {
      status.style.color = "#ff8b8b";
      status.textContent = "A subject and a Jellyfin user are required.";
      return;
    }

    const user = selectedLinkUser();
    const administrator = !!user && user.isAdministrator;
    if (administrator && q("link-admin-confirm").value.trim() !== user.username) {
      status.style.color = "#ff8b8b";
      status.textContent = "Type the administrator account name to confirm this link.";
      return;
    }

    status.textContent = "Adding…";
    try {
      const response = await ApiClient.ajax({
        type: "POST",
        url: url("link"),
        data: JSON.stringify({
          issuer: q("link-issuer").value.trim(),
          subject: q("link-subject").value.trim(),
          userId: userId,
          confirmAdministrator: administrator,
        }),
        contentType: "application/json",
      });
      const result = await response.json().catch(() => ({}));
      if (!response.ok || !result.linked) {
        status.style.color = "#ff8b8b";
        status.textContent = result.message || "Could not add the link.";
        return;
      }

      status.textContent = "Linked " + (result.username || "the account") + ".";
      q("link-subject").value = "";
      q("link-admin-confirm").value = "";
      toggleLinkAdminConfirm();
      await loadLinks();
      await loadAudit();
    } catch (error) {
      status.style.color = "#ff8b8b";
      status.textContent = "Could not add the link: " + error;
    }
  });

  loadConfig();
  loadLinks();
  loadAudit();
  loadUsers().then(loadPending);
}
