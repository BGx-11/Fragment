# Fragment website

Publish the contents of `website/` as a static site. The entry point is `index.html`. No build, runtime, access tokens or environment variables are needed. Keep the assets together and serve the site over HTTPS so the clipboard buttons work.

For a local preview, run `py -3 -m http.server 4370 --bind 127.0.0.1 --directory website` from the repository root and visit http://127.0.0.1:4370/.

The walkthrough at `/#how` uses the released app. The 1.4 screenshots show a split 7z archive containing Fragment’s PNG layers, SVG icon, font and README. Keep the window at 960 × 600 for all three screenshots and export at 1.5×. After replacing images, check that the highlights in `website/style.css` still line up with the controls.

Use `fragment.iambgx.in` as the production domain with `website/` as the publish directory. The canonical link, social metadata, app description and sitemap all point to `https://fragment.iambgx.in/`. The social preview uses the screenshot from the public release tag.

To prepare a ZIP for a static host, run the following in PowerShell from the repository root. Use a new output filename for a fresh export.

```powershell
New-Item -ItemType Directory -Path dist -Force | Out-Null
Compress-Archive -Path .\website\* -DestinationPath .\dist\Fragment-website.zip
```

## Updating the release

The links are pinned so the download and displayed checksum always refer to the same build. Update the version, download URLs, tag links, preview image URL, file size, software metadata and SHA-256 in `website/index.html` together. Compare the download against the published checksum. Check both download buttons, the screenshot viewer and mobile navigation.

The example in `website/site.js` uses the measured checkpoints from the optional ZIP64 test in `tests/SaverChecks.cs`. If rerunning that example, keep the displayed sizes, slider steps and readings in sync. Results vary with compression and archive layout.
