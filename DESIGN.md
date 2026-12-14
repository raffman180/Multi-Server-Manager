---
name: Enshrouded Server Manager [RM]
description: Flammenaltar – a dark control panel where the server is a fire you tend.
colors:
  charcoal: "#161414"
  rail: "#121010"
  ash: "#1E1B19"
  ash-raised: "#26221F"
  hairline: "#2A2522"
  cinder: "#3A332E"
  log: "#100E0D"
  smoke: "#E9E4DE"
  smoke-dim: "#BDB5AE"
  smoke-muted: "#9A918A"
  ember: "#E8772E"
  ember-hot: "#F08A44"
  ember-ink: "#1A0E06"
  flame: "#F2C14E"
  shroud: "#8E6BD8"
  shroud-text: "#C9B6F5"
  coal-red: "#E0664F"
  coal-red-text: "#F59A84"
typography:
  page-title:
    fontFamily: "Segoe UI Variable Display, Segoe UI Semibold, Segoe UI"
    fontSize: "28px"
    fontWeight: 600
  tile-value:
    fontFamily: "Segoe UI Variable Display, Segoe UI Semibold, Segoe UI"
    fontSize: "24px"
    fontWeight: 600
  section-title:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "17px"
    fontWeight: 600
  body:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "14px"
    fontWeight: 400
  hint:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "12.5px"
    fontWeight: 400
  log:
    fontFamily: "Cascadia Mono, Consolas"
    fontSize: "12.5px"
    fontWeight: 400
rounded:
  control: "4px"
  segment: "8px"
  panel: "10px"
  chip: "14px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "16px"
  lg: "24px"
  page: "40px"
components:
  button-primary:
    backgroundColor: "{colors.ember}"
    textColor: "{colors.ember-ink}"
    rounded: "{rounded.control}"
    height: "36px"
  button-primary-hover:
    backgroundColor: "{colors.ember-hot}"
  button-secondary:
    backgroundColor: "{colors.ash-raised}"
    textColor: "{colors.smoke}"
    rounded: "{rounded.control}"
    height: "36px"
  button-stop:
    backgroundColor: "{colors.ash-raised}"
    textColor: "{colors.coal-red-text}"
    rounded: "{rounded.control}"
  panel:
    backgroundColor: "{colors.ash}"
    rounded: "{rounded.panel}"
    padding: "16px"
  rail:
    backgroundColor: "{colors.rail}"
    width: "220px"
  save-bar:
    backgroundColor: "{colors.charcoal}"
    height: "48px"
  chip-on:
    backgroundColor: "#1FE8772E"
    textColor: "{colors.smoke}"
    rounded: "{rounded.chip}"
---

# Enshrouded Server Manager – Design

## Overview

Operate-mode Windows app (WPF on .NET 10, WPF-UI 4.3) for running an Enshrouded dedicated server. Direction "Flammenaltar": the server is the flame altar of the game. Cold ash when off, embers while it starts, a gold flame when players can join. Brand lives in that one metaphor and in precise details; everything else is calm, scannable and native.

The one authored motion moment is the flame gauge on the overview: its height eases to the level of the server state (off 0, updating .24, starting .42, online .86, saving .18) and breathes by ±2 % while online. It honours the Windows "show animations" setting.

## Colors

- **Charcoal / rail / ash** are the ground, the navigation rail and every panel. Hairlines separate rows; no shadows.
- **Smoke** (three steps) is all text. Muted smoke is the floor for readable text (contrast ≥ 4.5:1 on ash).
- **Ember** is the only action colour: the primary button, the selected rail mark, selected segments and chips, focus.
- **Flame gold** means "live": the Online state, the saved confirmation, values that differ from the default.
- **Shroud violet** means risk only: missing admin password, closed firewall, changes waiting for a restart. Never for plain information.
- **Coal red** is for errors and the stop/delete actions.

## Typography

Segoe UI Variable (falls back to Segoe UI on Windows 10). Display cut for page titles, the server name and tile values; text cut everywhere else. Monospace only for the log and the JSON editor. No uppercase tracked labels, no eyebrows above headings.

## Layout

- Rail 220 px on the left, pages on the right, a full-width save bar of 48 px at the bottom.
- The pages start below the 32 px title bar; page padding 40 px.
- Overview: a 200 px flame column spanning the page, header with the 32 px server name, the address with a copy button and the actions on the right; four tiles (players, uptime, next restart, one attention tile); the log fills the rest.
- Settings and rules are rows in rounded groups: label and hint on the left, the control on the right. Content columns stop at 980 px.
- Reference sizes: 1280 × 800 and the minimum window 1100 × 720.

## Elevation & Depth

Flat. Depth comes from three surface steps (rail darkest, ground, ash panels, ash-raised for hover) and 1 px hairlines. Dialogs dim the window.

## Shapes

4 px for inputs and buttons, 8 px for segment bars and notices, 10 px for panels and tiles, fully rounded chips.

## Components

- **Tile:** label (13 px muted), value (24 px display, tabular figures), one note line. Values stay short (05:00, 0 / 16, warten), the note carries the rest.
- **Attention tile:** shows the single most important open point in this order: setup → admin password → changes waiting → firewall → last backup. Risk states use shroud violet; clicking opens the page that fixes it.
- **Save bar:** autosave after 700 ms; the bar confirms every save with a time stamp, errors in coal red; Ctrl+S or the Save button save at once; "Restart now" appears when server settings changed while it runs.
- **Rail item:** icon + label, ember mark on the left when selected, a violet dot on Groups while the admin password is missing.
- **Chip:** toggle for tags and permissions, check mark and ember wash when on.
- **Empty states:** a cinder icon, one line that says what is missing, one that says what to do.

## Do's and Don'ts

- Do keep ember for actions and flame gold for live state; don't use either as decoration.
- Do use violet only when something is at risk.
- Do write German and English for every text (Strings.cs / HelpText.cs); keep tile values short enough for 1100 px.
- Don't add emoji; use Fluent icons.
- Don't add a second animation; the flame is the moment.
