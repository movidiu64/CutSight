# Programs that end in a crash

A crash that is not told is the worst fault that CutSight can have. So each program here is safe as it stands, and says below
some of its lines how the same line would look with a mistake in it that ends in a crash. `CrashTests` runs the safe program, which
has to stay silent, and then the program with each of the mistakes, one at a time: the crash has to be told, on its line and as what it is.

```
G00 X60. Z5.
=> G00 X60. Z-5. ! rapid
G01 Z-4. F200
=> G01 Z-40. F200 ! shank holder +1
```

After `!` stands all that is told on the first line with a contact:

| Word | What runs into what |
|---|---|
| `rapid` | A rapid through the stock |
| `shank`, `holder`, `spindle` | What is above the flutes, the holder, or the nose of the spindle, into the stock |
| `fixture`, `chuck`, `chuck2`, `tailstock` | The tool or its holder into what holds the part |
| `table` | The tool or its holder into the table C of a mill with five axes |
| `wire` | The wire through a clamp |
| `tight` | A shank that goes along a wall of the stock with next to no room, or touches it |
| `below` | A tool far under the part |
| `change` | The turret turns right beside the bar |
| `machine`, `lean` | Past the travel of the machine, or the lean of the wire |

`?` after a word: only if each axis rapids at its own speed. `~`: only with a size that is assumed, so a warning. `^`: on a probing move, where the
probe may have touched the stock before. `+1`: the crash is
told that many lines further on. Nothing after `!`: a change that looks bad and is safe, so nothing may be told.

The test also asks that the list of checks has a warning or an error exactly when something is told.

A new program has invented geometry, short, with round numbers. Work out by hand what each mistake runs into before you run the
test: what CutSight says is no proof here. Put in the safe twin that is only just clear, too.

Not told: a wall or a sliver of 0.04 mm or less, which may only be what the program was rounded by, and a pin that is smaller than a cell of the
stock in every direction (an eighth of the thinnest tool, or more on a large part), unless it is in the middle of a circle.

    dotnet test tests/CutSight.Core.Tests --filter CrashTests

Crashes made at random are in `RandomCrashTests` (mills), `RandomTurnCollisionTests` (lathes) and `RandomSameCrashTests`: see
[the table](../programs/README.md#parts-at-random).
