# DID Door, Window and Curtain Wall Schedule

An add-in for Revit 2026 that draws your door, window and curtain wall schedule for you. Each type gets its own
legend with an elevation, an optional floor plan, dimensions, a title and a table of values. It can also make a
section, a 3D view and a sheet for each type.

## Install

You don't need a terminal.

1. Open the [latest release](../../releases/latest) and download the `.zip` file under **Assets**.
2. Right-click the downloaded file, choose **Extract All**, and open the extracted folder.
3. Close Revit.
4. Double-click **Install.cmd**.
5. Start Revit 2026. If Revit asks about an unsigned add-in, choose **Always Load**.

Windows may warn you about a file from the internet. Click **More info**, then **Run anyway**. The add-in is not
code-signed, and the full source is in this repository if you want to check it first.

You'll find the buttons on the **DID** tab, in the **DID Schedule** panel.

## Make a schedule

1. Click **Door / Window / CW**.
2. Pick Door, Window or Curtain Wall.
3. Tick the types you want. Choose where the code comes from (Type Mark or Mark), the fields, the scale and the
   view options.
4. Click **Create legends**.

If a legend already exists, you can update it or keep it. Updating redraws what the add-in drew and leaves your
own notes in place. If you changed the size of a type or the grid of a curtain wall, you get a new legend and the
old one stays until you delete it.

One undo removes a whole run.

Curved and angled curtain walls are drawn unfolded in elevation, and their plan shows the real panels and
mullions from above.

## Section, 3D view and sheet

Tick **Section, 3D and sheet (uses assemblies)** to get these too. It is off by default because it changes your
model:

- One element of each type is put into a Revit assembly called `DID-<code>`.
- The assembly gets a section and a 3D view. The section does not show the host wall.
- A sheet called `DID-<code>` holds the legend, the section and the 3D view. Revit does not allow section or 3D
  views inside a legend, so the sheet is where they come together.

Viewports you move stay where you put them. If you move the element used in the assembly, the section cut does not
follow it.

To clean up, click **Remove DID assemblies**. It removes the views, sheets and assemblies the add-in made and
keeps your elements and legends. Anything you added notes or tags to is kept and listed.

Don't use Delete on a DID assembly. Revit would delete the elements inside it as well.

## Uninstall

Close Revit and double-click **Uninstall.cmd** in the extracted folder. If you used the section and sheet option,
run **Remove DID assemblies** in those projects first. Legends you made stay in your project.

## Limits

- Revit 2026 on Windows only.
- Linked models are not read.
- Sloped glazing and curtain systems are not supported.
- Holes inside a curtain panel are not drawn.
- A door in a curtain wall always shows its swing to the left.
- Some families draw differently in a legend than in the model. You get a plain outline and a warning for those.

This is a new add-in. Try it on a copy of your project first.

## Build from source

You need the .NET 8 SDK and Revit 2026.

```powershell
dotnet build src/DwcSchedule.Revit -c Release
powershell -ExecutionPolicy Bypass -File tools\install.ps1
```

Tests:

```powershell
dotnet test tests/DwcSchedule.Core.Tests
dotnet test tests/DwcSchedule.Ui.Tests
dotnet test tests/DwcSchedule.Revit.Tests   # starts and closes its own Revit
```

`tools\package.ps1 -Version x.y.z` builds the release zip.

## License

MIT. The template file `assets/DID_Seed_R2026.rvt` is derived from Autodesk sample content that ships with Revit
and is not covered by that license.
