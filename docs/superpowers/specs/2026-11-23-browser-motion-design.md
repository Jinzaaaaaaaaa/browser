# Browser Motion Design

## Intent

Make browser controls feel responsive while keeping the address bar visually steady. The user chose a light, consistent motion scope.

## Goals

- Remove hover and keyboard-focus color changes from the top and new-tab search borders. Keep input caret, text selection, and suggestions as focus feedback.
- Add short, consistent visual feedback to shared buttons and settings toggles.
- Replace toggle-thumb width animation with transform animation so it does not relayout the settings row.
- Keep existing tab and menu transitions; do not add page-load choreography to WebView content.

## Approaches

- **Light and consistent (selected):** use existing WPF styles, short control feedback, and transform-based toggle motion. This keeps the incumbent dark interface and protects browser responsiveness.
- **More expressive across views:** add larger page and settings transitions. This adds more motion and work than the user selected.

## Motion budget and constraints

- Button feedback: 100–150 ms.
- Toggle thumb travel: 160–180 ms, with transform-only stretch.
- No new width, height, margin, or position animations for control feedback.
- No dependencies, new timers, or animation loops.
- Preserve keyboard operation and disabled states.
- Treat performance gains as static improvements until runtime profiling is available.
