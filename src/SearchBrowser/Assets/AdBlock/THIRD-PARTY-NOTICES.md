# Ad-blocking third-party components

`resources.json` combines resources from the projects below. Source snapshots used to build it are included under `ThirdParty`.

- **Search Browser native bridge and adblock-rust 0.13.6**: MPL-2.0. Bridge source, manifest, lockfile, and license are in `ThirdParty/SearchBrowserNativeAdBlock`.
- **Brave adblock-resources**: MPL-2.0. Snapshot commit `b4d89fe5c43611ccb373161605d9f7168146c962`; source and license are in `ThirdParty/BraveAdBlockResources`.
- **Brave procedural filter runtime**: MPL-2.0. Source is `ThirdParty/procedural_filters.ts`; compiled runtime is `procedural-filters.js`.
- **uBlock Origin**: GPL-3.0-or-later. Snapshot commit `b8a305eec6fbfa2269b1321c58783191b24de7f0`; the scriptlet and replacement-resource source used for the bundle and its license are in `ThirdParty/uBlock`.

The application preserves the upstream resource data and notices. Filter rules are downloaded from their publishers and remain subject to each publisher's license and terms.
