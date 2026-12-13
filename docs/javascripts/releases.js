/* fineQ release downloads — client-side GitHub Releases API.
   Loaded from [project].extra_javascript; it only renders on the Download page. */
(function () {
  "use strict";

  var DEFAULT_REPO = "eliamarinen/fineQ";
  var CACHE_TTL = 10 * 60 * 1000; // 10 minutes

  function root() {
    return document.getElementById("fineq-releases");
  }

  function settings() {
    var el = root();
    var repo = (el && el.dataset.repo) || DEFAULT_REPO;
    var api = (el && el.dataset.api) ||
      "https://api.github.com/repos/" + repo + "/releases?per_page=20";
    return { repo: repo, api: api };
  }

  function esc(value) {
    return String(value == null ? "" : value).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  }

  function bytes(n) {
    if (!n && n !== 0) return "";
    var units = ["B", "KB", "MB", "GB"];
    var i = 0;
    while (n >= 1024 && i < units.length - 1) { n /= 1024; i += 1; }
    return (i === 0 ? n : n.toFixed(1)) + " " + units[i];
  }

  function platform(asset) {
    var n = asset.name.toLowerCase();
    if (/(macos|darwin|osx|universal)/.test(n) || /\.dmg$/.test(n)) return "macOS";
    if (/(windows|win32|win64|win-)/.test(n) || /\.(msi|exe)$/.test(n)) return "Windows";
    if (/\.(tar\.gz|tgz)$/.test(n)) return "Source";
    if (/\.zip$/.test(n)) return "Archive";
    return "Other";
  }

  function label(asset) {
    var n = asset.name.toLowerCase();
    if (/\.dmg$/.test(n)) return "Disk image";
    if (/\.(msi|exe)$/.test(n)) return "Installer";
    if (/\.zip$/.test(n)) return "ZIP archive";
    if (/\.(tar\.gz|tgz)$/.test(n)) return "Tarball";
    return "Download";
  }

  function assetRow(asset) {
    return (
      '<li class="fineq-asset">' +
        '<a class="fineq-asset__link" href="' + esc(asset.browser_download_url) + '" rel="noopener">' +
          '<span class="fineq-asset__platform">' + esc(platform(asset)) + "</span> " +
          '<span class="fineq-asset__name">' + esc(asset.name) + "</span>" +
        "</a>" +
        '<span class="fineq-asset__meta">' + esc(label(asset)) +
          (asset.size ? " · " + esc(bytes(asset.size)) : "") +
          (asset.download_count
            ? " · " + esc(asset.download_count) + (asset.download_count === 1 ? " download" : " downloads")
            : "") +
        "</span>" +
      "</li>"
    );
  }

  function releaseBlock(release) {
    var assets = (release.assets || []).filter(function (asset) {
      return asset.state === "uploaded" && asset.browser_download_url;
    });
    var order = { macOS: 0, Windows: 1, Archive: 2, Source: 3, Other: 4 };
    assets.sort(function (a, b) { return order[platform(a)] - order[platform(b)]; });
    var date = release.published_at ? release.published_at.slice(0, 10) : "";
    var title = release.name || release.tag_name;
    return (
      '<article class="fineq-release">' +
        "<h2>" + esc(title) +
          (release.prerelease ? ' <span class="fineq-badge">pre-release</span>' : "") +
        "</h2>" +
        '<p class="fineq-release__meta">' + esc(release.tag_name) +
          (date ? " · " + esc(date) : "") + "</p>" +
        (assets.length
          ? '<ul class="fineq-assets">' + assets.map(assetRow).join("") + "</ul>"
          : '<p class="fineq-empty">No downloadable assets are attached to this release. ' +
            '<a href="' + esc(release.html_url) + '">View it on GitHub</a>.</p>') +
      "</article>"
    );
  }

  function render(releases) {
    var el = root();
    if (!el) return;
    var published = releases.filter(function (release) { return !release.draft; });
    if (!published.length) {
      el.innerHTML =
        '<p class="fineq-empty">No releases have been published yet. ' +
        "Builds will appear here once a release with attached assets is created. " +
        '<a href="https://github.com/' + esc(settings().repo) + '/releases">Browse releases on GitHub</a>.</p>';
      return;
    }
    el.innerHTML = published.map(releaseBlock).join("");
  }

  function readCache(api) {
    try {
      var raw = sessionStorage.getItem("fineq:releases:" + api);
      if (!raw) return null;
      var cached = JSON.parse(raw);
      if (Date.now() - cached.at > CACHE_TTL) return null;
      return cached.releases;
    } catch (error) {
      return null;
    }
  }

  function writeCache(api, releases) {
    try {
      sessionStorage.setItem("fineq:releases:" + api, JSON.stringify({ at: Date.now(), releases: releases }));
    } catch (error) { /* private mode or storage disabled */ }
  }

  function fail(message) {
    var el = root();
    if (!el) return;
    el.innerHTML =
      '<p class="fineq-empty">' + esc(message) + " " +
      '<a href="https://github.com/' + esc(settings().repo) + '/releases">Open the releases page on GitHub</a>.</p>';
  }

  function load(force) {
    var el = root();
    if (!el || (el.dataset.loaded === "true" && !force)) return;
    var api = settings().api;
    el.dataset.loaded = "true";
    el.innerHTML = '<p class="fineq-empty">Loading releases…</p>';

    var cached = force ? null : readCache(api);
    if (cached) { render(cached); return; }

    fetch(api, {
      headers: { Accept: "application/vnd.github+json" },
      cache: "no-store"
    })
      .then(function (response) {
        if (response.status === 403 || response.status === 429) {
          throw new Error(
            response.headers.get("X-RateLimit-Remaining") === "0"
              ? "The GitHub API rate limit was reached. Try again in a few minutes."
              : "Releases could not be loaded right now."
          );
        }
        if (!response.ok) {
          throw new Error("Releases could not be loaded (HTTP " + response.status + ").");
        }
        return response.json();
      })
      .then(function (releases) {
        if (!Array.isArray(releases)) throw new Error("Unexpected response from the GitHub API.");
        writeCache(api, releases);
        render(releases);
      })
      .catch(function (error) {
        fail(error.message || "Releases could not be loaded.");
      });
  }

  var bound = false;

  function start() {
    if (!root()) return;
    load(false);
    if (bound) return;
    bound = true;
    document.addEventListener("click", function (event) {
      var button = event.target.closest("[data-fineq-reload]");
      if (button) load(true);
    });
  }

  if (window.document$ && typeof window.document$.subscribe === "function") {
    window.document$.subscribe(start);
  } else if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", start);
  } else {
    start();
  }
})();
