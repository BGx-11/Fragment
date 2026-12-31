# Fragment website

Publish the contents of `website/` as a static site. The entry point is `index.html`. No build, runtime, access tokens or environment variables are needed. Keep the assets together and serve the site over HTTPS so the clipboard buttons work.

For a local preview, run `py -3 -m http.server 4370 --bind 127.0.0.1 --directory website` from the repository root and visit http://127.0.0.1:4370/.

The walkthrough at `/#how` uses the released app. The 1.5 screenshots use a split 7z archive containing Fragment’s PNG layers, SVG icon, font and README. Capture the second part over **Preview files**, the completed **Compare modes** check and the **.png** sidebar filter after **Only matches**. Keep the window at 960 × 600 and export at 1.5×. Use the selection view for `docs/fragment.png`. After replacing images, check that the highlights in `website/style.css` still line up with the controls.

## Local checks

Run `node tests/WebsiteChecks.cjs` from the repository root to check the split file examples, local links, assets and release metadata. Optionally append the path to the published ZIP to verify its checksum too.

- **Check split files** reads only filenames. Try the example, then select a complete set and repeat with a middle part omitted. A continuous run of names can still lack the final part. Use **Test archive** in the app to verify contents.
- **Verify download** uses the browser’s SHA-256 implementation over HTTPS or localhost. Test with the original release ZIP and a different small file. The result should change from a match to a mismatch. The browser rejects files over 16 MiB before reading them. Manual PowerShell instructions work without JavaScript.
- Neither tool sends files to a server. Use the browser’s Network panel to confirm that selecting files makes no requests.
- Check the tour at phone width, open a screenshot, advance with the arrow keys or a swipe and close with Escape. With reduced motion enabled, all three steps should still be accessible.

## Publishing

Use `fragment.iambgx.in` as the production domain with `website/` as the publish directory. The canonical link, social metadata, app description and sitemap all point to `https://fragment.iambgx.in/`. The social preview uses the screenshot from the public release tag.

To prepare a ZIP for a static host, run the following in PowerShell from the repository root. Use a new output filename for a fresh export.

```powershell
New-Item -ItemType Directory -Path dist -Force | Out-Null
Compress-Archive -Path .\website\* -DestinationPath .\dist\Fragment-website.zip
```

## Updating the release

The links are pinned so the download and displayed checksum always refer to the same build. Update the version, download URLs, tag links, preview image URL, file size, software metadata and SHA-256 in `website/index.html` together. Compare the download against the published checksum. Check both download buttons, the screenshot viewer and mobile navigation.

The example in `website/site.js` uses the measured checkpoints from the optional ZIP64 test in `tests/SaverChecks.cs`. If rerunning that example, keep the displayed sizes, slider steps and readings in sync. Results vary with compression and archive layout.
