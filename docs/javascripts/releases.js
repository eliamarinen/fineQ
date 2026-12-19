/* fineQ release downloads: client-side GitHub Releases API.
   Loaded from [project].extra_javascript; it only renders on the Download page. */
(function () {
  "use strict";

  var DEFAULT_REPO = "eliamarinen/fineQ";
  var CACHE_TTL = 10 * 60 * 1000; // 10 minutes
  var INTERNAL_ASSET = /^(appcast\.xml|updates\.json|releases|releases\.win\.json)$/i;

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

  function isUserAsset(asset) {
    if (!asset || asset.state !== "uploaded" || !asset.browser_download_url) return false;
    var name = asset.name || "";
    if (INTERNAL_ASSET.test(name)) return false;
    if (/\.nupkg$/i.test(name)) return false;
    return true;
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
    if (/setup\.exe$/.test(n) || /\.msi$/.test(n)) return "Installer";
    if (/portable\.zip$/.test(n)) return "Portable zip";
    if (/\.exe$/.test(n)) return "Executable";
    if (/\.zip$/.test(n)) return "ZIP archive";
    if (/\.(tar\.gz|tgz)$/.test(n)) return "Tarball";
    return "File";
  }

  function sortKey(asset) {
    var n = asset.name.toLowerCase();
    var p = platform(asset);
    var pOrder = { macOS: 0, Windows: 1, Archive: 2, Source: 3, Other: 4 }[p];
    var fOrder = 9;
    if (/\.dmg$/.test(n)) fOrder = 0;
    else if (/setup\.exe$/.test(n) || /\.msi$/.test(n)) fOrder = 0;
    else if (/portable\.zip$/.test(n)) fOrder = 1;
    else if (/\.zip$/.test(n)) fOrder = 1;
    return pOrder * 10 + fOrder;
  }

  function assetRow(asset) {
    return (
      "<tr>" +
        '<td class="fineq-release-table__platform">' + esc(platform(asset)) + "</td>" +
        '<td class="fineq-release-table__file">' +
          '<a href="' + esc(asset.browser_download_url) + '" rel="noopener">' +
            esc(asset.name) +
          "</a>" +
          '<span class="fineq-release-table__kind">' + esc(label(asset)) + "</span>" +
        "</td>" +
        '<td class="fineq-release-table__size">' + esc(asset.size ? bytes(asset.size) : "-") + "</td>" +
        '<td class="fineq-release-table__count">' +
          esc(asset.download_count != null ? asset.download_count : "-") +
        "</td>" +
      "</tr>"
    );
  }

  function releaseBlock(release, isLatestStable) {
    var assets = (release.assets || []).filter(isUserAsset);
    assets.sort(function (a, b) { return sortKey(a) - sortKey(b); });
    var date = release.published_at ? release.published_at.slice(0, 10) : "";
    var title = release.name || release.tag_name;
    var state = release.prerelease
      ? ' <span class="fineq-release__state">Pre-release</span>'
      : (isLatestStable ? ' <span class="fineq-release__state">Latest</span>' : "");
    var metaParts = [release.tag_name];
    if (date) metaParts.push(date);
    return (
      '<section class="fineq-release">' +
        '<div class="fineq-release__header">' +
          "<h2>" + esc(title) + state + "</h2>" +
          '<span class="fineq-release__meta">' + esc(metaParts.join(" · ")) +
            ' · <a href="' + esc(release.html_url) + '" rel="noopener">Notes</a>' +
          "</span>" +
        "</div>" +
        (assets.length
          ? '<table class="fineq-table fineq-release-table">' +
              "<thead><tr>" +
                "<th>Platform</th>" +
                "<th>File</th>" +
                '<th class="fineq-release-table__size">Size</th>' +
                '<th class="fineq-release-table__count">Downloads</th>' +
              "</tr></thead>" +
              "<tbody>" + assets.map(assetRow).join("") + "</tbody>" +
            "</table>"
          : '<p class="fineq-empty">No installers are attached to this release. ' +
            '<a href="' + esc(release.html_url) + '" rel="noopener">View it on GitHub</a>.</p>') +
      "</section>"
    );
  }

  function render(releases) {
    var el = root();
    if (!el) return;
    var published = releases.filter(function (release) { return !release.draft; });
    if (!published.length) {
      el.innerHTML =
        '<p class="fineq-empty">No releases are published yet. ' +
        '<a href="https://github.com/' + esc(settings().repo) + '/releases">Browse releases on GitHub</a>.</p>';
      return;
    }
    var latestStableSeen = false;
    el.innerHTML = published.map(function (release) {
      var isLatestStable = false;
      if (!release.prerelease && !latestStableSeen) {
        isLatestStable = true;
        latestStableSeen = true;
      }
      return releaseBlock(release, isLatestStable);
    }).join("");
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
      '<a href="https://github.com/' + esc(settings().repo) + '/releases">Open GitHub Releases</a>.</p>';
  }

  function load(force) {
    var el = root();
    if (!el || (el.dataset.loaded === "true" && !force)) return;
    var api = settings().api;
    el.dataset.loaded = "true";
    el.innerHTML = '<p class="fineq-empty">Loading releases...</p>';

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
              ? "GitHub API rate limit reached. Try again in a few minutes."
              : "Couldn't load releases right now."
          );
        }
        if (!response.ok) {
          throw new Error("Couldn't load releases (HTTP " + response.status + ").");
        }
        return response.json();
      })
      .then(function (releases) {
        if (!Array.isArray(releases)) throw new Error("Unexpected response from the GitHub API.");
        writeCache(api, releases);
        render(releases);
      })
      .catch(function (error) {
        var msg = error && error.name === "TypeError"
          ? "Couldn't reach GitHub Releases."
          : ((error && error.message) || "Couldn't load releases.");
        fail(msg);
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
