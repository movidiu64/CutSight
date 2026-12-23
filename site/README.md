# The guide site

The guide at <https://movidiu64.github.io/CutSight/>, made with [Starlight](https://starlight.astro.build).

```sh
cd site
npm ci
npm run dev      # http://localhost:4321/CutSight/
npm run build    # into site/dist
```

- English pages are in `src/content/docs`, Romanian ones with the same names in `src/content/docs/ro`. A page without a
  Romanian version shows the English one with a note.
- The pages of the controls, *Settings in the program* and *AI programs* come from `../docs` (and the table of the controls
  from `../README.md`) at every build, by `sync-docs.mjs`. Change them there. Their Romanian versions, where there are any,
  are in `ro` and are changed by hand.
- Links between pages are relative (`../measure/`), so that they work under any address.
- Pictures use invented programs only. The window and its cards come from `interface-pictures.zip` of the test build.
- `.github/workflows/site.yml` publishes the site when `main` changes.
