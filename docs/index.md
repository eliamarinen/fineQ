---
title: fineQ
description: Cue-based show control for audio, fades, MIDI, and OSC.
hide:
  - navigation
  - toc
---

<section class="fineq-hero">
  <div class="fineq-hero__brand">
    <img class="fineq-hero__logo" src="assets/logo.svg" alt="" width="72" height="45">
    <h1 class="fineq-hero__title">fineQ</h1>
  </div>

  <figure class="fineq-hero__media">
    <img src="https://i.postimg.cc/43xBCJzy/shot-1x-(1).png" alt="fineQ cue list, transport controls, and inspector" loading="eager">
  </figure>

  <p class="fineq-hero__subtitle">
    Show control for audio, fades, MIDI, and OSC. Build a cue list, hit Space to fire the next cue, and keep Esc ready if something goes wrong.
  </p>

  <div class="fineq-hero__actions">
    <a class="md-button md-button--primary fineq-cta" href="releases/">Download fineQ</a>
    <a class="md-button fineq-cta" href="manual/">User Manual</a>
  </div>
</section>

<section class="fineq-section">
  <h2>What you can run with it</h2>
  <dl class="fineq-list">
    <div>
      <dt>Standby-safe GO</dt>
      <dd>Double-GO cooldown and optional key-up re-arm stop accidental double fires. When a press is blocked, the GO button turns red.</dd>
    </div>
    <div>
      <dt>Audio and fades</dt>
      <dd>Drop in sound files, trim on the waveform, loop or change playback rate, pick an output device, and fade levels with 4 curves.</dd>
    </div>
    <div>
      <dt>Groups and playlists</dt>
      <dd>Fire children together on a timeline, step through manually, pick one at random, or run a shuffled playlist with crossfades.</dd>
    </div>
    <div>
      <dt>Show Mode</dt>
      <dd>Lock the cue list read-only before doors open so a stray click cannot change timings, levels, or targets. Stays locked on relaunch.</dd>
    </div>
    <div>
      <dt>MIDI and OSC</dt>
      <dd>Send OSC messages and MIDI notes, CC, program changes, or MSC to other gear. Trigger fineQ from consoles or controllers.</dd>
    </div>
    <div>
      <dt>Single-file shows</dt>
      <dd>Shows save as portable <code>.fineq</code> bundles with undo history, colors, flags, and warnings for missing files or offline devices.</dd>
    </div>
  </dl>
</section>

<section class="fineq-section fineq-note">
  <p>
    <strong>On a Mac? Use <a href="https://qlab.app/">QLab</a> for live shows.</strong>
    fineQ is an independent project inspired by it. QLab is still more stable and reliable on macOS.
  </p>
</section>

<section class="fineq-section">
  <h2>Typical show workflow</h2>
  <ol class="fineq-workflow">
    <li>
      <strong>Build the cue list.</strong>
      Drag audio files into the list, add fades, waits, groups, and memos, then number and color the cues that matter.
    </li>
    <li>
      <strong>Check it before doors.</strong>
      Preview cues without moving the playhead, audition tracks privately on headphones, and clear any warnings.
    </li>
    <li>
      <strong>Run the show.</strong>
      Turn on Show Mode, press Space for GO, and double-tap Esc to hard-stop if a fade is too slow.
    </li>
  </ol>
</section>

<section class="fineq-section">
  <h2>Platforms</h2>
  <div class="fineq-platforms">
    <div>
      <h3>macOS <span class="fineq-platform-state">Available</span></h3>
      <p>Runs on macOS 13 and later. Audio, fades, groups, MIDI, OSC, custom shortcuts, and update checks are working today.</p>
      <a href="releases/">Download for macOS</a>
    </div>
    <div>
      <h3>Windows <span class="fineq-platform-state">In progress</span></h3>
      <p>A native Windows version is being built against the same cue engine. No public installer is posted yet.</p>
      <a href="windows-parity/">Read the parity map</a>
    </div>
  </div>
</section>

<section class="fineq-section fineq-footer-cta">
  <p>Free for personal, non-commercial use. Venues, businesses, and client work require a commercial license.</p>
  <div class="fineq-hero__actions">
    <a class="md-button md-button--primary fineq-cta" href="manual/getting-started/">Read the manual</a>
    <a class="md-button fineq-cta" href="macos/">Developing</a>
  </div>
</section>
