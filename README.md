# Overclock

A BepInEx mod for ULTRAKILL that adds three time-bending abilities: **Sandevistan**, **Time Stop** and **Dead Eye**. The world slows down or freezes, but you keep moving, shooting and reloading at full speed.

## Abilities

| Key | Ability | What it does |
|-----|---------|--------------|
| `X` | **Sandevistan** | Press to turn it on, press again to turn it off. The world runs at 15% speed while you stay at full speed and leave colored afterimages of your weapon. |
| `C` | **Time Stop** | Press to freeze the world (1% speed) for 5 seconds. |
| `Z` | **Dead Eye** | Hold to slow the world to 25% speed, left-click enemies to mark them, and release to fire one revolver shot at each mark. |

Only one ability can be active at a time. Each one shows a bar above your HUD while it is active and while it recharges.

### Sandevistan

- Works like a battery: 6 seconds of charge that drains while active and refills from empty to full over 25 seconds.
- Turn it off early to keep the remaining charge. You can turn it on again whenever it has some charge, without waiting for a full refill.
- While it is active:
  - Headshots deal 20% more damage.
  - Every hit has a 20% chance to deal 20% more damage.
  - Each kill adds 10% of the maximum duration (this can go past the maximum, so chaining kills keeps it running) and refills 22% of your dash stamina.

### Time Stop

- An inverted-color sphere grows out from you as time stops, then shrinks away and leaves the world grey.
- Revolver shots and railcannon beams hang in the air as bullets, then all fire at once from where they hang when time resumes. The Screwdriver railcannon's harpoon is a physical projectile, so it isn't frozen.
- You float in place instead of falling (can be turned off).
- When time resumes, a shockwave ring races outward.
- 30 second cooldown.

### Dead Eye

- Up to 6 marks. Enemy weak points are highlighted in yellow, and marks on a head are shown in yellow and hit for a lethal critical.
- The shots fire when you release the key, when you have placed every mark, or after 6 seconds.
- Needs a revolver in your loadout. Your weapons don't fire while you are marking.
- 10 second cooldown. Releasing without marking anything costs no cooldown.

### General

- Dying resets every cooldown and refills Sandevistan.
- Abilities end on scene change and respect the pause menu.
- Game audio is pitched down while the world is slowed.
- Disabled while you are in a [Jaket](https://github.com/xzxADIxzx/Join-and-kill-em-together) multiplayer lobby, since slowing time for one player would desync everyone else.

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) into your ULTRAKILL folder, then start the game once so BepInEx creates its folders.
2. Download `Overclock-v0.0.3.zip` from [Releases](https://github.com/AmirrezaAminrad/Overclock/releases).
3. Extract it into `ULTRAKILL/BepInEx/plugins/`, so you end up with `BepInEx/plugins/Overclock/Overclock.dll`.

### Optional Time Stop sound

Time Stop can play a sound when it starts, and the same sound reversed when time resumes. No sound ships with the mod. To add one, convert any audio file to raw 16-bit mono 44.1 kHz PCM, name it `timestop.pcm` and put it next to `Overclock.dll`:

```
ffmpeg -i your-sound.mp3 -ac 1 -ar 44100 -f s16le timestop.pcm
```

## Configuration

After the first launch, edit `BepInEx/config/overclock.sandevistan.deadeye.cfg`. Times are in real seconds.

| Section | Setting | Default | Meaning |
|---------|---------|---------|---------|
| `Sandevistan` | `Key` | `X` | Toggle key |
| | `WorldTimeScale` | `0.15` | World speed while active |
| | `Duration` | `6` | Maximum charge |
| | `Cooldown` | `25` | Time to recharge from empty to full |
| | `Afterimages` | `true` | Leave weapon afterimages |
| `TimeStop` | `Key` | `C` | Activation key |
| | `WorldTimeScale` | `0.01` | World speed while stopped (lowest allowed: `0.005`) |
| | `Duration` | `5` | How long time stays stopped |
| | `Cooldown` | `30` | Cooldown after it ends |
| | `FloatInAir` | `true` | Hang in the air instead of falling |
| `DeadEye` | `Key` | `Z` | Hold key |
| | `WorldTimeScale` | `0.25` | World speed while marking |
| | `Duration` | `6` | Marking time before it fires on its own |
| | `Cooldown` | `10` | Cooldown after firing |
| | `MaxMarks` | `6` | Shots per Dead Eye |

## How it works

- **Slow motion:** the mod drives the game's own `TimeController`, so parries, hitstop and pausing keep working. It also scales the physics step so slow motion stays smooth.
- **Full-speed player:** at startup a Harmony transpiler rewrites every `Time.deltaTime` and `Time.fixedDeltaTime` read in the player and weapon classes (movement, guns, punches, the whiplash, weapon charges) to use real time while an ability is active. Your velocity and the forces on you are scaled for each physics step, and weapon animators switch to unscaled time.
- **Self-check:** if a game update leaves the transpiler with nothing to patch, it logs an error to the BepInEx console instead of failing silently.

## Building from source

Requirements: the [.NET SDK](https://dotnet.microsoft.com/download) (6 or newer) and ULTRAKILL with BepInEx 5 installed. The project references the game's `Managed` DLLs and BepInEx's core DLLs. Nothing from the game is included in this repository.

The project expects to sit at `ULTRAKILL/_mods_src/Overclock`:

```
cd "<ULTRAKILL>/_mods_src"
git clone https://github.com/AmirrezaAminrad/Overclock.git
cd Overclock
dotnet build -c Release
```

To build it anywhere else, point `GameDir` at your game folder. Use forward slashes and keep the trailing slash:

```
dotnet build -c Release -p:GameDir=C:/SteamLibrary/steamapps/common/ULTRAKILL/
```

The build copies `Overclock.dll` into `BepInEx/plugins/Overclock/`. Close the game before you build, or the copy will fail.

## License

[MIT](LICENSE)

Overclock is a fan-made mod. It is not affiliated with or endorsed by Arsi "Hakita" Patala or New Blood Interactive.
