# Pen lab

A page to eyeball how a shell does against a plate, outside the game. It compiles the mod's own shell and hit code
(`ShellDesign`, `ShellAero`, `ArmorMaterial`, `ImpactRules`, `EnergyModel`, `PartTags`), so what it shows is what the game
decides, not a copy of it. Unity, BepInEx and the game's cannon are replaced by small stand-ins (`Stubs/`). The mod's default
settings are read from the `Config.Bind` lines of `Armor Mod/ArmorFragmentsPlugin.cs`, embedded when it is built (build again
after changing a default).

Needs the .NET 10 SDK.

    dotnet run --project tools/pen-lab

It prints the address (http://localhost:5058) and opens the page. `-- --no-browser` leaves the browser closed; `PENLAB_URL`
sets another address.

## The page
- **Shell**: what the Shell panel sets: caliber, muzzle velocity, length, filler, hardness and quality (the casing's brittleness
  follows from them), sphere, AP cap, windshield, and (with filler) an instant or delay fuze with its delay and sensitivity.
- **Plate**: thickness, hardness (BHN), quality, face-hardened.
- **Shot**: angle from the plate's normal, range (the shell is flown there with the mod's air drag), and how many shots the batch fires.
- **The verdict**: the shot without its random parts (the result, the numbers behind it, and a drawing of the shot from the side).
- **The batch**: the same shot fired many times with the random parts (the ricochet angle's shift, the shatter roll), tallied.
  **Fire the batch again** rolls new dice.
- **Charts**: how thick a plate of this steel it gets through by range (at 0 degrees and at the chosen angle); a map of angle against
  thickness colored by outcome, striped where it may shatter; and the shatter chance by impact speed.
