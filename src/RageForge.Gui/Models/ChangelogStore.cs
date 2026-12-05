/* RAGEFORGE - Changelog Store & Post-Update Version Tracking */

using System.IO;

namespace RageForge.Gui.Models;

public sealed record ChangelogRelease(string Version, string Date, string Title, IReadOnlyList<string> Highlights);

public static class ChangelogStore
{
    private static readonly string VersionFilePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RageForge", "lastversion.txt");

    public static IReadOnlyList<ChangelogRelease> Releases { get; } =
    [
        new(
            "v0.13.3",
            "Current Release",
            "All-in-One Packs, Audio Transcripts & Column Sorting, Dark Mode Default & UI Polish",
            [
                "Unified Tag Packs, Video Transcripts, and Radio Packs into a single portable .json export & import under Settings... -> Tag Packs & Labels (auto-detects both combined packs and individual files, live-reloads radio data, and removes redundant Import/Export buttons from the Radio tab).",
                "Added Audio / Radio Transcripts to the Audio preview pane (with station/kind badge, Copy, and shared Pop Out window), full-text transcript search in the Audio tab, and a 'With Transcript' filter pill.",
                "Audio tab & preview now display resolved radio catalog song names as a live fallback whenever no user or tag-pack label exists (without modifying your own saved labels).",
                "Replaced the Audio tab 'Offset (Clusters)' dropdown with clickable column headers (Name, Group, Tracks, Length, Format, Size, Archive) supporting ascending/descending sort, matching the Textures tab.",
                "Improved RAD Video Tools (Bink 2) setup instructions to clearly guide users to run the installer first and select the installed radvideo64.exe, with a heads-up warning that blocks accidentally picking the installer .exe.",
                "Made Dark Mode the default for fresh installs, removed the redundant top-right theme toggle button (still available under View -> Dark Theme and Settings... -> Appearance), and completed a UI uniformity pass (semantic theme brushes, consistent labels & tooltips, cleaned-up menus, and removed legacy settings dialogs).",
            ]),
        new(
            "v0.13.2",
            "Previous Release",
            "Two-Stage Updater, Radio Pause/Play, UI Contrast & Precautionary Notice Cleanup",
            [
                "Replaced one-step update action with an explicit two-stage updater under Settings -> Updates & About: Step 1 downloads and extracts the build so you can inspect it via 'Open Download Folder', and Step 2 ('Install & Restart') applies it only on explicit click — updates are never applied automatically on restart.",
                "Fixed the version label under Settings -> Updates & About to display the real release version instead of the static assembly version.",
                "Live Radio controls streamlined to Start/Stop Radio, Pause/Play (resumes at the exact position), Skip, and Test Intro/Outro; active Radio tab text now stays white even with Gaming. RGB active.",
                "Unified Audio Preview Play and Pause into a single Play / Pause toggle button and centered the Video Transcript Copy and Popout icons.",
                "Precautionarily neutralized certain third-party repository/title terms in README.md and THIRD_PARTY_NOTICES.md until further notice to reduce automated DMCA scanner exposure (while preserving full MIT/Apache-2.0 author attributions).",
            ]),
        new(
            "v0.13.1",
            "Previous Release",
            "Full Radio Pack Export & Import (Catalog, Song Intros/Outros, Ads & Stingers)",
            [
                "Upgraded Radio Export/Import to full portable Radio Packs (crabforge-radio-pack.json), bundling catalog, DJ song intros/outros (radio_host_links.json), ads/news/stingers (radio_correlations.json), and clip durations in one file.",
                "Import Radio Pack... auto-detects full Radio Packs as well as individual radio_catalog.json, radio_host_links.json, or radio_correlations.json files and live-reloads without restarting.",
            ]),
        new(
            "v0.13.0",
            "Previous Release",
            "Video Tab, Central Preferences, Toggleable Tag & Transcript Packs, BCPack BC3/4/5 & Live Radio Overhaul",
            [
                "Added a dedicated Video tab (Ctrl+4) with full-text & transcript search, resolution/duration/size sorting, filter pills, and live right-hand Video Preview & Transcript Popout.",
                "Added a central Preferences window (one-click Settings) with Appearance (accent & background presets + full-spectrum Custom HSV color pickers + Gaming. RGB + Reset), Tag Packs & Labels, Keybindings, inline Presets editor, Tools & Decoders, and Updates & About.",
                "Added non-destructive toggleable Tag Packs and Video Transcript Packs under Settings -> Tag Packs & Labels (enable/disable/remove individual JSON packs live without overwriting personal tags).",
                "Added high-contrast accent highlights for active top-bar tabs, view pills, and filter chips.",
                "Added clean-room BCPack BC3/BC4/BC5 texture decoding, Ped fabric baking & tinting, and a PSIN (.pso) XML/JSON/Schema/Hex metadata inspector.",
                "Overhauled Live Radio with strict artist/title intro/outro matching, short station stinger fallbacks, tunable Transitions sliders, 3-window background preloading, smart two-step Skip, auto-scrolling Debug Log, responsive layout, and Catalog Export.",
            ]),
        new(
            "v0.12.2",
            "Previous Release",
            "Smooth GPU Texture Zoom, Toggleable Model Layers & Random Asset Keybind",
            [
                "Textures preview right-hand sidebar width is now persistent across sessions.",
                "Replaced ScrollViewer-based image zoom with GPU RenderTransform cursor-anchored wheel zoom and drag-pan in both the Textures preview and ViewerWindow, eliminating layout flicker and scaling artifacts.",
                "Added collapsible Layers (N) checklists with per-layer visibility checkboxes, Solo, All, and None controls to both the 3D Model Preview sidebar and Models -> Peds.",
                "Added a configurable Random Asset keybind (default: X, rebindable under Settings -> Keybindings...) to jump to a random asset in the active list across Explorer, Models, Peds, Textures, Audio, Radio, Favorites, and ViewerWindow.",
            ]),
        new(
            "v0.12.1",
            "Previous Release",
            "Rename, Color & Preset Tagging in Textures & Models Tabs",
            [
                "Added Rename... (F2 / R), Set Color, Apply Preset, Preset hotkeys, and multi-select batch tagging/renaming to both the Textures and Models tabs.",
                "Live Texture Preview title now updates immediately when renaming a texture.",
            ]),
        new(
            "v0.12.0",
            "Previous Release",
            "Radio Redesign, Unified Models Hub, Textures Tab, 3D Relations & BCPack BC1 Fix",
            [
                "Redesigned the Radio tab into two clean sub-tabs (Live Radio | Browse & Manage) with a dedicated Hero Player Card, full-height station list, horizontal mix settings/export bar, slim playback mini-bar when browsing, and station playlists ordered with Songs first and Host/Chatter/Ads cleanly underneath.",
                "Unified Models, World, and Peds into a single Models (Ctrl+2) top-level tab with Browse | World | Peds sub-tabs, added Layer selector + Rotate/Wire/Textures/Lock Cam/First Person/Reset controls to Peds, and updated top shortcuts to 6 tabs (Ctrl+1..6).",
                "Added a dedicated Textures (Ctrl+3) top-level tab with .ttpf store browsing, #td dictionary inspection, live preview with R/G/B/A channel toggles, PNG export, Favorites, Copy Hash, and persistent resizable/sortable columns.",
                "Added 3D Model Relations in the right-hand 3D Preview sidebar showing all referenced textures (Albedo, Normal, Terrain, Material, Embedded) with non-blocking cursor-following hover previews (configurable under View -> Hover Preview Size), one-click PNG / Export All PNGs, and Open-in-Textures jump.",
                "Fixed BCPack BC1 (0x04) decoding for inverted 4-color blocks (c0 < c1 with code 3), eliminating thousands of false black/transparent speckles on UI textures while preserving genuine 3-color blocks.",
                "UX & Polish: W/S & A/D keyboard browsing for Models and Textures, global First-Person (F) mouse-lock and input isolation across World, Peds, ModelPreview, and ViewerWindow, mouse Back/Forward side-button navigation, persistent Explorer Gallery/List view mode, automatic hiding of empty (0-item) categories, WrapPanel filter chips with More/Less toggle, active filter badges, and the new CrabForge app/splash/tray icon.",
            ]),
        new(
            "v0.11.2",
            "Previous Release",
            "Gapless Live Radio Playback, Host Lead-In Intros & Radio Catalog Import",
            [
                "Fixed mid-song audio cutoffs in Live Radio Mode by aligning live playback windows to song boundaries and pre-buffering the next segment in the background.",
                "Improved Live Radio intros: stations with host lines now play a Host lead-in before fading into the song, and Skip jumps to the start of the next song's host intro.",
                "Added an Import Radio Catalog... button in Radio Settings & Export to import a local radio_catalog.json with instant hot-reload (no restart required), plus support for custom catalog stations.",
                "Hardened tools/match_radio_hosts.py against short generic-phrase false positives.",
            ]),
        new(
            "v0.11.1",
            "Previous Release",
            "Native Linux x64 Support & Song-Specific Radio Host Matching",
            [
                "Added native Linux x64 GUI & CLI support (PR #1 by Eazykiller): PulseAudio/PipeWire audio output (PulseAudioOut), Wine Bink 2 video lookup, case-insensitive archive scanning, Linux shell updater, install/publish scripts, and automated CrabForge-gui-linux-x64.zip GitHub releases.",
                "Added optional song-specific Host intro/outro matching (forSong in radio_catalog.json and Host: <SongTitle> labels) plus a standalone local faster-whisper matching helper (tools/match_radio_hosts.py).",
            ]),
        new(
            "v0.11.0",
            "Previous Release",
            "Live Radio Mode, Synchronized Station Zapping & Right-Pane FPS Fix",
            [
                "Upgraded the Radio Simulator into a full Live Radio Mode with a synchronized 60-minute broadcast clock across all stations, instant zapping (< Prev / Skip / Next > or clicking another station while listening), optional 85 ms radio tuning static, shared global ads & news toggle, live track progress bar, and selectable 15 / 30 / 60 min WAV mix export.",
                "Fixed First-Person mode (F) in the right-hand 3D Model Preview Sidebar so WASD/Space/Ctrl fly smoothly without switching list items or triggering presets, and Esc exits First-Person cleanly.",
                "Updated auto-updater and repository links to SKBwastaken/CrabForge.",
            ]),
        new(
            "v0.10.0",
            "Previous Release",
            "BCPack BC7 Textures, Offline Radio Simulator, 3D Cavity Shading & Explorer World Preview",
            [
                "Added clean-room BCPack BC7 (0x1C) texture decoding and full material color-candidate fallback ordering, raising textured #ft model coverage from ~66% to ~97%.",
                "Added Offline Radio Simulator in the Radio tab: Simulate Radio (live continuous station mix with real 0xBD INTRO/OUTRO marker timing, DJ talkover ducking, crossfades, and Stinger/Ident transitions), Export Mix (.wav), synced Volume slider + Mute, and an active playing indicator icon next to the station name.",
                "Added AWC 0xBD marker parsing, native 0x11/0x02/0x13/0x67/0x69 radio metadata parsing, and JSON export in RageForge.Core/Audio.",
                "Upgraded 3D viewport shading with subtle Blender-style cavity/edge depth and a fixed 3-point studio light rig; fixed Auto-Rotate pausing on wheel zoom or Alt-Tab, and fixed ViewerWindow First-Person mode (F) so WASD no longer switches assets and Esc exits FPS cleanly.",
                "Enabled the right-hand 3D preview sidebar for Explorer -> World / Map, Interiors, and Map Placements with Time-of-Day and Water controls.",
            ]),
        new(
            "v0.9.4",
            "Previous Release",
            "CrabForge Branding Polish Hotfix",
            [
                "Updated remaining user-visible \"RageForge\" strings to \"CrabForge\" across Tag Pack exports (crabforge-tags.json), .glb glTF generator metadata, dialogs (What's New, Welcome, RAD Video Setup, Viewer Window title), update/status tooltips, and CLI output while keeping all legacy data paths and auto-update compatibility intact.",
            ]),
        new(
            "v0.9.3",
            "Previous Release",
            "3D Preview Auto-Rotate & Lock Camera Hotfix",
            [
                "Fixed 3D Preview Auto-Rotate stalling after orbiting, panning, zooming, or moving the camera manually; it now pauses during interaction and smoothly resumes after 1.5s with a cubic-bezier ease-in curve.",
                "Added a Lock Cam toggle button to the right-hand 3D Model Preview Sidebar to keep the current camera angle when switching between models.",
            ]),
        new(
            "v0.9.2",
            "Previous Release",
            "3D Models Tab & Preview Sidebar, First-Person Camera, Windows Column Resizing & Smooth Startup",
            [
                "Added standalone Models tab (Ctrl+4) and a resizable ~4:3 right-hand 3D Model Preview Sidebar with live orbit/pan/zoom, Rotate/Wireframe/Textures/Reset controls, LOD/layer switcher, mesh & material stats, favorite toggle, pop-out Viewer Window button, and batch .glb export.",
                "Added First-Person fly camera mode (F) in World and all 3D viewports with mouse look, WASD movement, Space up, Ctrl down, Shift boost, mouse wheel speed control, and Esc cursor release.",
                "Added Radio Host Voice Lines support: Unassigned Host Banks group, Host Lines filter, and Label as Host Lines assignment.",
                "Upgraded all list views (Explorer, Models, Audio, Radio Banks/Songs/Station Tracks, Favorites) to 1:1 Windows Explorer resizable columns with horizontal scroll header sync, double-click divider auto-fit, and right-click Size Column / Size All Columns to Fit + visibility toggles.",
                "Added new soft-edge CrabForge logo & splash screen while archives, index, and .ttpf texture stores load in parallel off-thread (eliminating post-boot tree stutter), raised Explorer Audio cap to 200,000 rows, unified all left sidebars to 260px, and auto-closed the right preview pane on Explorer category changes.",
            ]),
        new(
            "v0.9.1",
            "Previous Release",
            "Audio Switching Stability & Radio Tab Polish",
            [
                "Fixed crashes and UI-thread hangs when rapidly switching audio archives by serializing WinMM playback/teardown on a dedicated background worker, removing cross-thread waveOutGetPosition calls, and making Opus decoding cancellable.",
                "Optimized waveform peak/RMS calculation for instant rendering on long tracks.",
                "Replaced the Radio station sort dropdown with clickable column header sorting (#, Title, Artist, Kind, Duration, Size, Archive) and removed the redundant bottom Radio player bar.",
            ]),
        new(
            "v0.9.0",
            "Previous Release",
            "CrabForge Rebrand, Standalone Audio & Radio Tabs",
            [
                "Rebranded to CrabForge while keeping existing local indexes, favorites, labels, colors, presets, and auto-updates fully compatible.",
                "Added standalone Audio tab (Ctrl+4) with fast AWC header inspection, automatic grouping (Music & Long Streams, Multichannel/Stems, Engines & Granular, Dialogue & Voice, SFX Banks), persistent header cache, and shared waveform preview.",
                "Added standalone Radio tab (Ctrl+5) with dynamic station registry parsing, playable Music Banks & Mixes, All Songs view with real song titles & durations, persistent song scan cache, optional user-supplied radio catalog support, sequential Play Station player, and ordered WAV export.",
                "Updated Favorites tab shortcut to Ctrl+6; all custom labels, colors, presets, and R/F2 rename hotkeys stay synced across Explorer, Audio, Radio, and Favorites.",
            ]),
        new(
            "v0.8.3.5",
            "Previous Release",
            "Find in List, Reveal in Archive, Rename Hotkey & Audio Fix",
            [
                "Added non-filtering Find in List (Ctrl+G, F3 / Shift+F3) to jump directly between matching files while keeping all surrounding archive rows visible.",
                "Added Reveal in Archive (right-click menu & Edit menu) to jump from any search/filtered result to its exact place inside the unfiltered archive.",
                "Added R hotkey for quick single and batch renaming (F2 continues to work as well).",
                "Fixed intermittent audio auto-play stops when stepping up/down tracks inside an archive.",
            ]),
        new(
            "v0.8.3.4",
            "Previous Release",
            "Presets, Tag Packs, 3D Mesh Filter & Audio Auto-Start",
            [
                "Added Rename & Color Presets with configurable keybinds (Settings > Rename & Color Presets..., Edit > Apply Preset, and right-click menu) with instant in-place updates.",
                "Made custom rename numbering globally consistent across all archives — repeated names automatically continue from the highest existing (N).",
                "Added portable Tag Pack export/import (Tools > Export/Import Labels & Colors...) and global/per-category tag visibility toggles (View > Custom Tags).",
                "Added 3D Viewer Sub-Mesh filter panel (Meshes toggle) to show/hide individual sub-meshes and cycle through texture slots.",
                "Added Audio Auto-Start checkbox next to Auto-Play to automatically play audio archives on selection, plus automatic RAD Video Tools (Bink 2) detection with setup/download links.",
            ]),
        new(
            "v0.8.3.3",
            "Previous Release",
            "Silent Updater & Update Check Cooldown",
            [
                "Check for Updates now immediately scans fresh release info and enforces a 15-second cooldown while scanning/waiting.",
                "Applying a staged update now runs completely silently without opening a visible Command Prompt window before restarting RageForge.",
            ]),
        new(
            "v0.8.3.2",
            "Previous Release",
            "Audio Waveform, Batch Rename & Color Tags",
            [
                "Added interactive audio waveform display (peak + RMS envelope with live playhead and click/drag scrubbing) in both the Explorer preview pane and standalone Audio Viewer.",
                "Added batch rename for multi-selected items (Shift+Click / Ctrl+Click, F2 or Rename...) with automatic (1), (2), (3) numbering.",
                "Added persistent color tagging for single or multiple items via Edit > Set Color and the right-click menu in both List and Gallery views.",
            ]),
        new(
            "v0.8.3.1",
            "Previous Release",
            "Two-Step Updater & Explorer Polish",
            [
                "Update checks now run 3 seconds after startup with a clean top-bar Update pill visible across all tabs.",
                "Split updating into two explicit steps: Download/Prepare first, then Apply & Restart only when you click it.",
                "Removed the duplicate Favorites node from the left Files tree (Favorites remains available in the top tab bar).",
            ]),
        new(
            "v0.8.3",
            "Previous Release",
            "Visual Gallery Browser, Datamining Tools & Disk Cache",
            [
                "Added visual Gallery / List browser with virtualized rows, size slider, and alpha checkerboard (credit @dvckie for the gallery idea).",
                "Added lazy thumbnails (#td, .ttpf, .png) with persistent 256 MB thumbnail disk cache (Tools > Clear Thumbnail Cache) and parallel .ttpf loading.",
                "Unified left Files tree hierarchy (.rpf + .ttpf) with Expand / Collapse buttons, live tree filter, and visual file-extension filter chips.",
                "Added Image Viewer RGBA channel toggles (R/G/B/A + Reset), Hex/ASCII binary inspector, Tools > Load Hash Names..., and Edit > Batch Export Converted....",
                "Added Set radvideo64.exe... picker, fixed WASD / arrow navigation in #td / audio viewers, cohesive UI pass, new crab app icon, and post-update Changelog.",
            ]),
        new(
            "v0.8.2",
            "Previous Release",
            "Virtualized Gallery, #td Thumbnails & Extension Filter Chips",
            [
                "Virtualized row-chunked Gallery view eliminates UI freezes on folders and texture stores with thousands of items.",
                "Added lazy thumbnail decoding for Texture Dictionary (#td) entries directly in Gallery view.",
                "Added visual file-extension filter chips below the toolbar to filter folders and categories by type.",
                "Added post-update Changelog popup and Settings > Changelog menu entry.",
            ]),
        new(
            "v0.8.1",
            "Previous Release",
            "Gallery Mode, Explorer Polish & Inline Audio/Video Preview",
            [
                "Added Gallery / List view toggle with adjustable tile size and transparency checkerboard.",
                "Added customizable column visibility, column resizing, and tree filtering in Explorer.",
                "Improved inline Audio & Bink 2 Video preview pane with scrubbing, volume persistence, and keyboard navigation.",
            ]),
        new(
            "v0.8.0",
            "Previous Release",
            "3D World Streaming, Ped Assembly & Favorites Manager",
            [
                "Added interactive 3D World mode with streaming map blocks, interiors, time-of-day presets, and water toggle.",
                "Added Peds mode to inspect assembled characters and animals in 3D and export them as .glb.",
                "Added Favorites manager with custom labels, folder notes, and fast search.",
            ]),
    ];

    public static bool ShouldShowAfterUpdate(Version current)
    {
        if (current.Major == 0 && current.Minor == 0 && current.Build <= 0)
            return false;
        try
        {
            if (!File.Exists(VersionFilePath))
                return true;
            var text = File.ReadAllText(VersionFilePath).Trim();
            if (!Version.TryParse(text, out var last))
                return true;
            var curNorm = Normalize(current);
            var lastNorm = Normalize(last);
            return curNorm > lastNorm;
        }
        catch
        {
            return false;
        }
    }

    public static void MarkSeen(Version current)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VersionFilePath)!);
            var n = Normalize(current);
            File.WriteAllText(VersionFilePath, $"{n.Major}.{n.Minor}.{n.Build}.{n.Revision}");
        }
        catch
        {
        }
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
