# Design rules

The launcher is a neutral container: white, black and grey. Colour comes from the mods.

- **A mod brings three things:** a short name, one colour and a flat drawing. A mod the launcher does not know gets the
  first two on its own (`ModPackLook`), so an author never has to prepare anything.
- **Seven degrees.** A slanted shape is something you can press or something that is chosen: buttons, switches, the
  selected mod. Text, lists, panels and pictures stay straight. Seven degrees is the slant of the italic letters.
- **One large slanted shape per page**, such as Play.
- **One typeface,** Barlow Condensed: semibold and upright for text, extra bold and italic for titles and buttons.
- **No** frames around buttons, shadows, glows or rounded corners.
- **Meaning keeps its colour:** red for danger and errors, yellow for warnings and updates.
- **Plain words.** The interface never says "Riivolution" or "XML" where "mod" and "file" will do.

Colours, sizes and corners live in `Views/Styles/Resources/Constants.axaml`. `Neutral50` is ink and `Neutral950` is paper.
