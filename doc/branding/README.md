# Meety — Branding package v1.1

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="banner/meety-banner-dark.svg">
    <img alt="Meety — Meet, simply." src="banner/meety-banner-light.svg" width="100%">
  </picture>
</p>

**Brand:** Meety  
**Wordmark:** `meety`  
**Tagline:** **Meet, simply.**  
**Design direction:** Concept D — two people forming an M  
**Typography:** Custom rounded brand lettering; Manrope for the application UI

## Brand story

Meety is a lightweight, self-hosted application for voice and video communication. Its identity should feel as approachable as the experience itself: a simple place for people to meet, without unnecessary barriers or infrastructure.

The name and tagline share a small piece of wordplay: `meet` + the final `y` of `simply` = `meety`.

**Meet, simply.** captures the idea of communication without unnecessary complexity. The comma gives the phrase a natural, calm pause. The relationship between the name and the tagline is intentional, but does not need to be explained every time the brand appears.

The symbol depicts two people facing inward, their joined silhouettes forming an abstract M. The two tones suggest distinct individuals coming together. The shape does not rely on a camera, chat bubble or lock, allowing Meety to evolve beyond its first conferencing release without replacing its identity.

## Logo system

| Light backgrounds | Dark backgrounds |
| --- | --- |
| ![Light theme branding](banner/meety-banner-light.png) | ![Dark theme branding](banner/meety-banner-dark.png) |

Use the light variant on white or pale surfaces and the dark variant on dark surfaces. Both are transparent; their names refer to the **background they are designed for**, not the color of the artwork.

- **Logo:** symbol and wordmark, no tagline. Preferred for navigation and compact headers.
- **Lockup:** symbol, wordmark and tagline. Preferred for landing pages, introductions and promotional materials.
- **Symbol:** standalone two-person M. Use where the brand is already established or space is limited.
- **Wordmark:** lowercase name alone, for narrow layouts where the symbol is impractical.
- **Monochrome:** use the dark ink or white variants when two colors are not possible.

The canonical artwork is the SVG set. Every letter is an outlined path: no font file, remote font request, script, external image reference or rendering-time font dependency is needed. The PNGs are raster exports of these same vector masters.

## Typography

| Role | Family | Weight |
| --- | --- | --- |
| Wordmark | Custom outlined lettering | Rounded bold |
| Tagline | Custom outlined lettering | Rounded regular |
| Suggested app headings | Manrope | 600–700 |
| Suggested app body | Manrope | 400–500 |

The brand wordmark and tagline are custom vector outlines reconstructed from the approved original light-theme concept banner. The bold rounded strokes, soft terminals are deliberately distinct from Manrope. The generated reference image does not identify a real typeface, so these outlines are not presented as a named or exact commercial font. Use the SVG artwork as supplied instead of typing the logo in a substitute font.

Manrope remains the suggested UI typeface, available at [Google Fonts](https://fonts.google.com/specimen/Manrope) and under the SIL Open Font License 1.1. No font files are included; obtain and self-host UI fonts separately under their license.

## Color palette

| Role | Light theme | Dark theme |
| --- | --- | --- |
| Primary / left figure | `#0D9488` | `#2DD4BF` |
| Accent / right figure | `#14B8A6` | `#99F6E4` |
| Wordmark / ink | `#102B3B` | `#F0FDFA` |
| Tagline / secondary ink | `#526873` | `#B4CFD2` |
| Surface | `#F0FDFA` | `#0B202A` |
| Filled icon background | `#0F766E` | `#0F766E` |

The banner backgrounds use additional subtle mint or deep-teal waves. The symbol itself is intentionally flat; do not add gradients, outlines or shadows to the core logo. The brand colors are not a complete accessible application UI palette: verify foreground/background contrast for text, controls and interaction states before use.

Machine-readable tokens are provided in [`palette/meety-colors.css`](palette/meety-colors.css) and [`palette/meety-colors.json`](palette/meety-colors.json). These are optional starting points, not a requirement to replace the application's existing theme.

## Usage guidelines

- Preserve the original proportions; do not stretch, rotate or change the relative position of the figures.
- Maintain clear space of at least one head diameter around the visible artwork when practical (approximately 26 units in the 120-unit master symbol).
- Use the standalone symbol or optimized favicon at very small sizes. Recommended starting widths: symbol 24 px, logo 140 px, tagline lockup 240 px. Verify readability in the actual context.
- Prefer the no-tagline logo in compact headers; the tagline is not required on every screen.
- Write the application name as **Meety** in prose, `meety` in the wordmark and repository identifier. Keep the tagline punctuation: **Meet, simply.**
- Avoid using locks or shields as part of the branding: they could imply security guarantees beyond the application’s actual capabilities.
- For informative images, use alt text such as `Meety — Meet, simply.`; use empty alt text for decorative repetitions adjacent to accessible branding text.

## Icons

<p align="center">
  <img alt="Meety app icon" src="icon/meety-icon-192.png" width="112">
  <img alt="Meety app icon at 64 pixels" src="icon/meety-icon-64.png" width="64">
  <img alt="Meety favicon at 32 pixels" src="icon/meety-favicon-32.png" width="32">
  <img alt="Meety favicon at 16 pixels" src="icon/meety-favicon-16.png" width="16">
</p>

The filled app icon uses a stable teal background and light two-tone mark so it works in either UI theme. The favicon uses a slightly enlarged symbol for legibility. The separate maskable PWA icon has a full-bleed background and a centrally padded mark; use it for the `maskable` purpose rather than the rounded-square icon.

## Banners

### Light

![Meety light banner](banner/meety-banner-light.png)

### Dark

![Meety dark banner](banner/meety-banner-dark.png)

The light and dark banners share the same exact logo geometry and layout. Both are 1500 × 500 (3:1), intended for repository headers and similar wide spaces. The social preview is 1280 × 640 (2:1), suitable for GitHub's social image setting. Check cropping when using them on other platforms.

## File inventory

| Directory | Contents | Recommended use |
| --- | --- | --- |
| `logo/` | Light, dark, monochrome-dark and monochrome-light logos and tagline lockups (SVG + PNG); standalone light and dark wordmarks (SVG) | App headers, README, printed materials |
| `icon/` | Transparent symbols (SVG + 512 px PNG); filled app icon (SVG + 16, 32, 48, 64, 128, 180, 192, 256, 512, 1024 px PNG); optimized favicon (SVG + 16/32/48/64 PNG + multi-size ICO); maskable icon (SVG + 512 px PNG) | Browser, PWA, app icons |
| `banner/` | Light and dark 1500 × 500 banners (SVG + PNG); 1280 × 640 dark social preview (SVG + PNG) | GitHub README and social sharing |
| `palette/` | CSS and JSON tokens | UI theming |

`mono-dark` means dark artwork for light backgrounds; `mono-light` means white artwork for dark backgrounds. All SVGs have descriptive titles and paths, with no external resources.

## Integration examples

### GitHub README

Place this package at `doc/branding/` in the Meety repository (or adjust paths to suit your chosen layout). At the top of the root README:

```html
<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="doc/branding/banner/meety-banner-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="doc/branding/banner/meety-banner-light.svg">
    <img src="doc/branding/banner/meety-banner-light.svg" alt="Meety — Meet, simply." width="100%">
  </picture>
</p>
```

Keep the project introduction and technical description beneath the banner. Replace the old tagline where it is used as a branding statement; retain literal descriptions of the link-based meeting workflow where they help explain functionality.

### Vite / web application

Copy only the required web assets into `src/Meety.Web/public/branding/`, for example `meety-logo-light.svg`, `meety-logo-dark.svg`, `meety-favicon.svg`, `favicon.ico` and the relevant app icons. Add to the HTML head:

```html
<link rel="icon" type="image/svg+xml" href="/branding/meety-favicon.svg">
<link rel="alternate icon" href="/branding/favicon.ico">
<link rel="apple-touch-icon" sizes="180x180" href="/branding/meety-icon-180.png">
```

For a theme-aware logo, use a `picture` element or choose the correct variant using the application's actual theme state. A `prefers-color-scheme` media query is appropriate when theme selection follows the OS; otherwise respect the user's explicit app theme.

### Optional PWA manifest

Use this excerpt only if a PWA manifest is introduced:

```json
{
  "name": "Meety",
  "short_name": "Meety",
  "theme_color": "#0F766E",
  "background_color": "#F0FDFA",
  "icons": [
    { "src": "/branding/meety-icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
    { "src": "/branding/meety-icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any" },
    { "src": "/branding/meety-maskable-512.png", "sizes": "512x512", "type": "image/png", "purpose": "maskable" }
  ]
}
```

No PWA functionality or native client is implemented by this package.

## Revision history

- **v1.1:** Replace Manrope branding lettering with rounded custom outlines based on the original concept banner. Keep Manrope for UI use only. Regenerate all affected PNG exports.
- **v1.0:** Initial vector branding package.

## Maintenance

Treat the SVG artwork as the master. When changing the logo, regenerate the corresponding PNG/ICO assets from the updated master rather than editing raster files independently. Keep the branding assets and documentation in the project repository under version control. The two-person symbol retains the clean vector geometry from Concept D. In v1.1 the brand lettering was reconstructed from the original approved light banner using smoothed vector outlines; the same lettering is used across all theme and monochrome variants. The original bitmap is a reference, not a font. The palette, symbol, icon set and banner layouts are otherwise unchanged.

This is the revised brand asset set, not a trademark clearance or a formal accessibility audit. The package does not modify the Meety application or its repository. Licensing for Meety’s own branding should be confirmed by the project owner; any UI typeface remains under its own license.
