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
    Show control for audio, fades, MIDI, and OSC. Build a cue list, press Space to fire the next cue, and keep Esc ready if you need to bail out.
  </p>

  <div class="fineq-hero__actions">
    <a class="md-button md-button--primary fineq-cta" href="releases/">Download fineQ</a>
    <a class="md-button fineq-cta" href="manual/">User Manual</a>
  </div>
</section>

<section class="fineq-section fineq-prose">
  <h2>What fineQ does</h2>
  <p>
    fineQ is a straightforward cue player for live shows. Drop audio files into a list, trim or loop them on the waveform, pick an output device, and fade levels with 4 curve shapes. When you need more than sound, add Wait, Control, Memo, MIDI, or OSC cues to the same list.
  </p>
  <p>
    Shows save as portable <code>.fineq</code> bundles with undo history, colors, and flags. If a file goes missing or an audio interface isn't plugged in, fineQ lists it under Warnings instead of pretending everything is fine.
  </p>

  <div class="fineq-capabilities">
    <div>
      <h3>Standby and safety</h3>
      <p>Double-GO cooldown and optional key-up re-arm keep shaky fingers from double-firing a cue. A blocked GO turns the button red. Switch on Show Mode before doors open and editing locks read-only, even after a relaunch.</p>
    </div>
    <div>
      <h3>Groups and playlists</h3>
      <p>Run child cues together on a timeline, step through them manually, pick one at random, or loop a shuffled playlist with crossfades between tracks.</p>
    </div>
    <div>
      <h3>Rehearsal tools</h3>
      <p>Preview fires a cue right away without touching the playhead. Audition sends an audio cue to a separate headphone output during tech.</p>
    </div>
    <div>
      <h3>MIDI and OSC</h3>
      <p>Send Note, CC, Program Change, or MSC messages, plus typed OSC arguments to lighting or sound consoles. Turn on remote triggers to fire cues from a controller or another machine.</p>
    </div>
  </div>
</section>

<section class="fineq-section fineq-note">
  <p>
    <strong>On a Mac? Use <a href="https://qlab.app/">QLab</a> for live shows.</strong>
    fineQ is an independent project inspired by it, and QLab is still more stable and reliable on macOS.
  </p>
</section>

<section class="fineq-section">
  <h2>Platforms</h2>
  <table class="fineq-table">
    <thead>
      <tr>
        <th>Platform</th>
        <th>Status</th>
        <th>Details</th>
      </tr>
    </thead>
    <tbody>
      <tr>
        <td>macOS</td>
        <td>Available</td>
        <td>macOS 13 and later. <a href="releases/">Download</a></td>
      </tr>
      <tr>
        <td>Windows</td>
        <td>Available</td>
        <td>Windows 10/11 (x64). <a href="releases/">Download</a> · <a href="windows-parity/">Parity map</a></td>
      </tr>
    </tbody>
  </table>
</section>

<section class="fineq-section fineq-footer-cta">
  <p>Free for personal, non-commercial use. Venues, businesses, and client work need a commercial license.</p>
  <div class="fineq-hero__actions">
    <a class="md-button md-button--primary fineq-cta" href="manual/getting-started/">Read the manual</a>
    <a class="md-button fineq-cta" href="macos/">Developing</a>
  </div>
</section>
