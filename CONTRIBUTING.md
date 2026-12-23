# Contributing to CutSight

Thanks for your interest. Bug reports, ideas and pull requests are welcome.

## Reporting a bug or asking for a feature

Open an [issue](https://github.com/movidiu64/CutSight/issues). For a bug, please include the CutSight version, your operating system, the steps that lead to the problem, what you expected and what happened, and any error message.

Is a program read wrong? Send the shortest part of it that shows the problem, with the control, what the machine does and what CutSight shows. **An issue is public**: leave out names, part numbers and anything that is not yours to share, or write a few lines with other numbers that go wrong the same way.

## Where help is most welcome

- What a control really does: the points [still to be checked](docs/controls/README.md#still-to-check), from a manual or from your machine.
- Programs that CutSight reads wrong, from any of the controls in the table.
- Another language for the interface.

## Pull requests

For anything larger than a small fix, open an issue first so we can agree on the approach before you spend time on it.

- How to build and test: [docs/building.md](docs/building.md). The conventions of the code are in [AGENTS.md](AGENTS.md), for people and for AI tools alike.
- Code, comments, commit messages and documentation are in English.
- Add tests for new behavior (a short G-code program in the test is often enough), with invented geometry: no programs from work; the existing tests must pass (`dotnet test tests/CutSight.Core.Tests` and `ctest` for the plugin).
- Describe user-visible changes under `## [Unreleased]` in `CHANGELOG.md`.

## License of contributions

CutSight is licensed under the [GNU GPL v3](LICENSE) (GPL-3.0-only). So that the project can keep being maintained and, if needed, offered under other terms, contributions are accepted under these conditions:

By submitting a contribution (a pull request, patch or any code or text meant for inclusion), you confirm that:

1. you wrote it yourself, or otherwise have the right to submit it under these terms;
2. it is licensed under GPL-3.0-only, like the rest of CutSight;
3. you also grant Ovidiu ([movidiu64](https://github.com/movidiu64)), the author and maintainer of CutSight, a perpetual, worldwide, non-exclusive, royalty-free and irrevocable license to use, modify, sublicense and distribute your contribution under other licenses as well, including proprietary ones.

You keep the copyright in your contribution and may use it in any way you like. If you do not agree with point 3, please say so in the pull request instead of submitting it.
