# Xer

<!-- impeccable:product-schema 1 -->

## Platform

android

## Product Purpose

Xer Mobile is the Android browser in this repository. Users browse real sites, organize tabs into Spaces, and manage local browsing history. The Windows desktop browser shares SearchBrowser.Core and a consistent visual identity.

## Stack

.NET MAUI, native Android WebView, SearchBrowser.Core JSON storage and privacy services, and Rust AdBlock. No new UI framework or database is required for the tabs and history enhancement.

## Capabilities and Constraints

Preserve existing Spaces, normal/private browsing boundaries, tracker protection, encrypted backups, bookmarks, downloads, and desktop behavior. Spaces organize tabs; their existence does not imply cookie isolation. Private sessions and screenshots must not be restored or persisted. History and tab search must stay local, without remote favicon requests.

## Brand Commitments

Keep the existing monochrome identity, desktop theme tokens, outline icons, dark and light themes, and compact mobile controls. The supplied specification describes Brave-inspired functional layouts, not Brave branding.

## Accessibility & Inclusion

Support at least 48 logical-unit interactive targets, text scaling, safe insets, screen-reader labels, and usable narrow-screen layouts. Avoid unnecessary motion.

## Evidence on Hand

Existing mobile source and theme dictionaries; user-provided Mobile Browser Enhancement specification attached on 2026-12-04. Reference screenshots were described in the specification but were not included in the attachment directory. Device performance and screenshots require an actual Android runtime, which is not currently connected.
