# AniScript

AniScript is a Unity package with runtime lip-sync components and editor tools.

## Install

### Add from a Git URL

In the consuming project's `Packages/manifest.json`, add the repository URL:

```json
{
  "dependencies": {
    "com.ted.aniscript": "https://github.com/<owner>/<repository>.git"
  }
}
```

Replace the URL with the actual repository URL. For a tagged release, append `#<tag>`.

### Add from a local folder

In `Packages/manifest.json`, point to this package's absolute path:

```json
{
  "dependencies": {
    "com.ted.aniscript": "file:E:/path/to/AniScript"
  }
}
```

Alternatively, use Unity Package Manager's **Add package from disk...** and select this folder's `package.json`.

## Use

Add `LipsyncGM` to a character GameObject and configure its viseme slots and mouth bones. The package's editor windows are available under **Tools > Animator > Lipsync GM**: **Lipsync GM**, **Lipsync GM Pose Editor**, and **LStime Generator**. Other editor utilities are available in the component inspector. Runtime scripts are in `Runtime/`; Unity-only editor tools are in `Editor/`.

**LStime Generator** saves the `.lstime` next to the source audio under the same name, replacing any earlier one without asking. It has two inputs. Clips of any **Load Type** work, including **Streaming**. **Text + Audio** aligns the text you provide to the audio. **Voice Only (Rhubarb)** detects mouth shapes directly from the audio with [Rhubarb Lip Sync](https://github.com/DanielSWolf/rhubarb-lip-sync), so no text is needed. Rhubarb only supplies the sounds: short transitional ones are skipped, and both inputs share the `LipsyncGM` **Audio Sync** and **Smoothing / Fast Speech** settings (defaults apply when no rig is assigned). Rhubarb is not bundled: a copy inside the project (such as the one in PuppetFace) is found automatically, otherwise use **Browse...** to select the executable and keep its `res` folder beside it. Use the **English** voice language for English recordings and **Any language** for everything else. In this mode, **Whole Folder** generates a `.lstime` for every audio clip in a folder, optionally including subfolders. With a rig assigned, **Play on Rig** plays the audio and its `.lstime` in the Scene view. Closing the window puts the rig's Time File, audio, and text back as they were; the generated files are kept.

In the **Lipsync GM** window, use **Export Visemes to BlendShapeManager** to export the base pose and populated viseme slots as OBJ files, then load them into the matching `PuppetFace.BlendShapeManager` for each affected `SkinnedMeshRenderer`. The export also maps PuppetFace phonemes to matching viseme names and clears stale per-cue blendshape indices. Assign the renderer to the manager's `Skin` field first. If you add `PuppetFace.LipSync` after exporting, use **Link LipSync to Blendshapes** to map its phonemes without exporting again. PuppetFace is optional: without it, both buttons do nothing except write a message to the Console. The FBX blendshape exporter is also available from the `LipsyncGM` component context menu when Unity's **FBX Exporter** package is installed.

The runtime component types are `LipsyncGM` and `LipsyncGM_input`, available to scripts in the consuming project after Unity resolves the package.
