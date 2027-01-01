# The converter for STEP files

`cutsight-step` turns a STEP file into triangles for the viewer. The reading and the geometry are done by [solidcore](https://github.com/tangency-labs/solidcraft/tree/main/solidcore), the open-source 3D kernel of [SolidCraft](https://github.com/tangency-labs/solidcraft) (Apache License 2.0), through SolidCraft's own crate for it (`crates/kernel-solidcore`, MIT or Apache 2.0). Both are used unchanged. Thank you to the people who make them.

```
cutsight-step part.step part.stl
```

It writes a binary STL in millimetres, each body placed where the assembly has it, and one line of JSON:

```json
{ "within": 0.00728, "bodies": [{ "name": "guide-plate", "triangles": 6166, "closed": true, "missing": 0 }], "problems": [] }
```

- `within`: how far a triangle may stand off the surface, mm. A 20,000th of the largest body, between 0.002 and 0.05 mm, and coarser when that gives more than 3 million triangles.
- `missing`: faces of the body without triangles.
- `problems`: `left_out` (a body), `face_left_out`, `open` (surfaces, not a solid), `unit` (not said clearly, taken as mm).
- When it fails, the reason is on the error output and the exit code is 1.

With an output that ends in `.igs`, the same solids are written as IGES in place of triangles (`cutsight-step part.step part.igs`): the export of the cut stock, which makes the STEP file itself.

In the viewer, `StepFile` (`src/CutSight.Core/Parts`) starts it and keeps the triangles.

## Build

```sh
src/CutSight.Step/build.sh windows out/step       # on Linux with rustup: the .exe and its licences
src/CutSight.Step/build.sh linux out/step-linux   # the same for Linux, for every distribution since glibc 2.28
src/CutSight.Step/build.sh --here                 # for this computer
```

`fetch.sh` gets the source of SolidCraft at a fixed commit into `solidcraft/`, which is not in this repository. The first build takes about 20 minutes and 6 GB of memory. The Windows workflow does it on Ubuntu, only when something in this folder has changed, and puts the results into all packages.

To run the viewer from the source with STEP files, copy both files of `out/step` beside the viewer. The tests of `StepFileTests` that need the real converter run when `CUTSIGHT_STEP` is its path:

```sh
CUTSIGHT_STEP=$PWD/src/CutSight.Step/target/release/cutsight-step dotnet test tests/CutSight.Core.Tests --filter StepFile
```

## A newer solidcore

It is young and changes every week, so the commit is fixed and a new one is compared first:

1. Change the commit in `fetch.sh`, run it and then `cargo update --workspace` here.
2. Build, and run the tests as above.
3. Compare sizes and volumes on many files with another kernel, such as Open CASCADE (`pip install cadquery-ocp`). Only for this check: it is not part of CutSight.

What was found with the commit of December 2026, against Open CASCADE 8.0, on 223 files (parts of the FreeCAD library, test files of SolidCraft, CamCraft, Open CASCADE, pythonOCC, CadQuery and NIST):

- 216 were read, 198 of them in less than 2 seconds. Three of the others have no solid in them.
- 60 parts of the library (screws, profiles, sprockets, washers): all read and closed; the volume of the exact shape is the same to 0.000001 %.
- 178 have a volume in both. The volume of the triangles is within 0.3 % of Open CASCADE for 160. Most of the others are test files with difficult seams and NURBS, some of which Open CASCADE itself reads wrong: for a cylinder and a dome the exact formula agrees with solidcore.
- Not read whole: a screw of Open CASCADE (2 faces missing) and four files that are damaged. The viewer says so.
- Slow: modelled threads and twisted blades, about 20 seconds; an engine of 1.3 m, 9 seconds. A robot and a car of 12 to 15 MB took longer than the minute they were given, in Open CASCADE too.
