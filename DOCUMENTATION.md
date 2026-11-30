# Custom Logo Documentation

Detailed documentation for the [Jellyfin Custom Logo Plugin](README.md).

- [How it works, and why it does it this way](#how-it-works-and-why-it-does-it-this-way)
- [Configuration reference](#configuration-reference)
- [Working alongside your own custom CSS](#working-alongside-your-own-custom-css)
- [The catalog icon](#the-catalog-icon)
- [Working alongside other plugins](#working-alongside-other-plugins)
- [Migrating from a hand-written CSS block](#migrating-from-a-hand-written-css-block)
- [Security](#security)
- [Compatibility](#compatibility)
- [Building](#building)
- [Releasing](#releasing)

## How it works, and why it does it this way

The obvious way to restyle Jellyfin is the built-in **Dashboard → General → Custom CSS** box. That
CSS is fetched by JavaScript *after* the web client has already booted, which is exactly why the
default Jellyfin logo flashes on screen for a moment before your own logo replaces it.

This plugin avoids that by writing the branding into the HTML document itself, before the browser
ever sees it:

1. `PluginServiceRegistrator` registers an [`IStartupFilter`][startupfilter] with Jellyfin's DI
   container. Jellyfin calls plugin service registrators from `ApplicationHost.Init(IServiceCollection)`
   during the host's `ConfigureServices`, so the registration lands in the same container ASP.NET
   Core later reads startup filters from.
2. ASP.NET Core applies that filter around `Startup.Configure`, which places `CustomLogoMiddleware`
   at the very front of the request pipeline, ahead of `UseStaticFiles`, which is what normally
   serves `index.html` off disk.
3. For `GET /web/` and `GET /web/index.html`, the middleware buffers the response, lets the rest of
   the pipeline produce the page, and only then injects a `<style>` block as the last element in
   `<head>` and rewrites the icon and title tags. Everything else falls straight through untouched.

Because the CSS is parsed as part of `<head>`, it applies on the **first paint**. There is no window
in which the default logo can appear.

Three consequences worth knowing:

- **Nothing on disk is modified.** Some older plugins patch `jellyfin-web/index.html` in place. That
  breaks on every web client update and fails outright on read-only container images. This plugin
  holds the branded copy in memory only.
- **No third-party plugin is required.** The community [File Transformation][filetransformation]
  plugin solves a similar problem, but it is a separate install and registers callbacks by
  reflection. Jellyfin has no native web-file transformation API of its own. `IStartupFilter` is a
  stock ASP.NET Core extension point that happens to be reachable from a Jellyfin plugin.
- **Uploads are inlined.** Uploaded images are embedded as `data:` URIs rather than served from a
  plugin endpoint. That removes an extra HTTP round trip, which matters here: an image still being
  fetched is an image not yet painted.

The result is cached and only rebuilt when the plugin configuration or the incoming markup changes.

### Buffering details

Buffering the response correctly needs three things that are easy to get wrong:

- The whole `IHttpResponseBodyFeature` is replaced, not just `Response.Body`. The static file
  middleware serves physical files with `SendFileAsync`, which bypasses `Response.Body` entirely.
- `Accept-Encoding` is dropped for the request. Response compression sits *downstream* of this
  middleware, so otherwise the buffer would contain gzip rather than HTML.
- `If-None-Match` and `If-Modified-Since` are dropped, because a `304` carries no body to rewrite.
  For the same reason `ETag` and `Last-Modified` are stripped from the response: the body no longer
  matches the file on disk, so those validators would be wrong.

## Configuration reference

Open **Custom Logo** in the dashboard's left-hand navigation, or go through
**Dashboard → Plugins → Custom Logo**.

| Setting | Notes |
| --- | --- |
| Replacement mode | `All logos`, `Only the logos I select`, or `Nothing`. `Nothing` leaves the served page untouched without uninstalling the plugin. |
| Individual logos | Splash, header, drawer and favicon toggles. Only consulted in `Only the logos I select` mode. |
| Logo source | An external URL, or a file uploaded here (max 2 MB). |
| Header text | `Default text`, `My custom text`, or `No text`, plus the text itself. `Default text` leaves whatever Jellyfin draws next to the logo; `No text` takes it away and gives the logo the whole header button. The text field is only read by `My custom text`, and an empty one behaves as `Default text`. |
| Appearance | Header logo height, drawer logo height, text height, text colour, text weight: all plain CSS values. The two logo heights and the text height are independent of each other; the text's width always follows its content. The three text fields only style your own header text. |
| Favicon | Uses the main logo unless you tick "use a different image". |

**Every field falls back to Jellyfin's own value when left empty.** The plugin then omits that
declaration entirely rather than substituting a default of its own, so clearing a field is how you
hand a detail back to the web client. Clear the logo itself and the plugin injects nothing at all.

Size fields accept a plain number and read it as `em`, since a unitless number is not a valid CSS
length and the browser would otherwise discard the declaration.

A configuration written before 2.0.0.1 has no mode stored, only the `Show the header text next to
the logo` tick box that preceded it. It is migrated as it is read, to whichever mode renders it
exactly as it rendered before: `My custom text` where a text was configured and shown, `Default
text` otherwise. Neither migrates to `No text`, because the old tick box never emptied the header
— unticking it only stopped the plugin adding its own text, leaving the web client's in place. Saving
the settings once retires the old flag for good.

Settings apply on the next full page load. Reload the web client with <kbd>Ctrl</kbd>+<kbd>F5</kbd>
(<kbd>Cmd</kbd>+<kbd>Shift</kbd>+<kbd>R</kbd> on macOS).

A logo URL is loaded by the **browser**, not by the server, so it has to be reachable from your
clients. If you want a logo that works everywhere including outside your network, upload the file
instead.

### Notes on specific targets

- **The browser tab title is out of scope.** It is not driven by the HTML: `libraryMenu.js` overwrites
  `document.title` with `ServerName` as soon as the client boots, which server-side is
  `ConfigurationManager.Configuration.ServerName`. Set it under
  **Dashboard → General → Server name**. Jellyfin already handles this, so the plugin does not touch
  it.
- **Header text placement.** The header logo and text only appear on pages without their own title.
  Jellyfin's `setTitle()` removes the logo classes and writes the page title instead, so on most
  subpages you see that title rather than your branding. That is stock behaviour.
- **Only the modern header has text of its own.** It is the server name, drawn on the header button
  next to the logo. The classic header has none at all: `libraryMenu.js` empties the title element
  before it applies the logo classes. `Default text` and `No text` therefore look identical there and
  differ only in the default ("Modern") layout, and in the TV and legacy layouts the header is the
  logo either way.
- **Logo height across the two headers.** The classic header applies the height to its own box and
  lets the width follow, via `background-size: auto 100%`. The modern header's logo is an `<img>`
  that `ServerButton` caps inline at `max-height`/`max-width: 1.25em`, so the plugin overrides both:
  the width cap is lifted whenever a logo is set, and the configured height is applied as an
  important `max-height`, which is what it takes to outrank an inline style. The height is restated
  root-relative for that header, because `em` there resolves against the `22px` MUI gives the icon
  rather than against the header, and the same number would otherwise mean two different sizes.
- **Drawer logo.** In jellyfin-web 12 the logo at the top of the dashboard side drawer is drawn by
  `DrawerHeaderLink`, a React/MUI list item whose icon is a plain `<img>` (height `2.5rem`, width
  following the image). The same component heads the main menu of the default ("Modern") layout, so
  the drawer toggle covers both. There is no Jellyfin-specific class on it, so the plugin targets
  MUI's stable global class name, `.MuiListItemIcon-root>img`. That is collision-free: every other list
  item icon in the web client is an SVG component. The legacy `.adminDrawerLogo img` rule is kept for
  older layouts. **Drawer logo height** only replaces the height, restated root-relative like the
  modern header's, so the width keeps following the logo's shape.
- **Header text on mobile.** Below `50em` the text is hidden by default and the header collapses to
  just the logo, matching Jellyfin's own narrow layout. This covers the default text as well as your
  own, so with a logo configured the server name goes too. `No text` ignores the toggle, having
  already taken the text away at every width.

## Working alongside your own custom CSS

The plugin marks exactly one thing `!important`: the `background-image` on
`.pageTitleWithDefaultLogo`. That one has to be forced, because Jellyfin's themes are applied after
the page loads and every stock theme sets a logo on precisely that selector.

Everything else is plain, unforced CSS, but the header rules are written as
`.pageTitleWithDefaultLogo.pageTitleWithLogo`, using two classes on purpose. jellyfin-web always
applies both together, and the two-class specificity beats the web client's own `.pageTitle` (which
sets `height: 1.7em`) and `.pageTitleWithLogo` (which sets `width: 13.2em`) regardless of stylesheet
order. Document order is not safe to rely on here: with code splitting, bundle CSS can be inserted at
runtime and therefore *after* the plugin's block. When those rules lost, the box stayed at the stock
height and clipped the logo top and bottom.

Your own `!important` still wins over all of it, since importance beats specificity.

The plugin exposes its values as custom properties, which is usually the tidiest way to adjust it:

```css
:root {
    --customlogo-size: 2em;          /* header logo height */
    --customlogo-drawer-size: 2.75rem; /* drawer logo height */
    --customlogo-text-size: 1.8em;   /* header text height */
    --customlogo-text-offset: 8em;   /* gap before the header text, widen for banner logos */
    --customlogo-header-text: "My Server";
}
```

`--customlogo-text-size` is the header text height, set independently of the logo height. There is
deliberately no fixed ratio between the two, since they are tuned by eye. The text's width is never
set: the header box is `width: auto` and the text is `white-space: nowrap`, so it always grows to fit.

`--customlogo-text-offset` defaults to the logo height, which suits roughly square logos. A wide
banner logo is drawn wider than it is tall, so increase this until the text clears it.

The default ("Modern") layout's header reads `--customlogo-modern-text-size` instead of
`--customlogo-text-size`, because its text sits in a box whose font size the plugin has to zero; see
[The header moved behind a hidden legacy view](#the-header-moved-behind-a-hidden-legacy-view). The
plugin keeps the two in step, so override both if you set the text height by hand, in `rem` rather
than `em` for the modern one.

If you previously replaced the logos with a hand-written CSS block, delete the logo rules from it;
otherwise the two fight over the same selectors. Keep any unrelated custom CSS as it is.

## The catalog icon

`manifest.json` carries an `imageUrl`. Jellyfin does **not** hand that URL straight to the browser
for installed plugins. `PluginManager.PopulateManifest` downloads the image *server-side* while the
plugin is being installed or updated, stores it next to the plugin, records it as `ImagePath` in the
plugin's `meta.json`, and the web client then loads it from `/Plugins/{id}/{version}/Image`. Only for
plugins that are not installed does the catalog use `imageUrl` directly.

Two things follow from that:

- **Adding or changing `imageUrl` has no effect on an already installed version.** The image is only
  fetched during install/update, so the icon appears after the next version is installed.
- **The filename matters.** Jellyfin derives it from the last URL segment, so the URL has to end in a
  real file name (`.../static/logo.png`). A URL ending in a slash or a bare query string will not
  produce a usable file.

Any host works: `raw.githubusercontent.com` is fine and needs no CDN, since the server does the
fetching.

## Working alongside other plugins

Buffering rather than short-circuiting is deliberate. [File Transformation][filetransformation],
which [Media Bar][mediabar] and Home Screen Sections build on, rewrites `index.html` as it travels
through the pipeline. Serving our own copy straight from disk would silently discard all of that and
break those plugins. Instead this plugin brands whatever the pipeline hands it, on top of everyone
else's changes.

File Transformation 3.x goes about it exactly the way this plugin does: an `IStartupFilter` that
installs a middleware, which buffers the response and transforms the buffer. Media Bar registers its
patch against `index.html`, the very file this plugin rewrites, and the two compose whichever of the
two middlewares ends up on the outside.

Running both does cost two things, neither of which breaks anything:

- **`index.html` may go out uncompressed.** File Transformation saves the client's `Accept-Encoding`
  before passing the request on, and re-compresses once it has transformed the body. This plugin
  removes that header, so when it runs first there is nothing left for File Transformation to
  compress with. Whether the page arrives compressed depends on which plugin loaded first.
- **`304 Not Modified` stops happening.** File Transformation builds an `ETag` from the transformed
  content and can answer a conditional request with `304`. It reads `If-None-Match` only after the
  rest of the pipeline has run, and by then this plugin has removed it, in either order. Every load
  of `index.html` transfers the full body.

Both are confined to `index.html` and to the times this plugin is switched on, since the request
headers are stripped only once a request has been identified as the web client index.

Ordering is therefore not something you need to configure: whatever produces `index.html`, the
branding is applied to the finished result.

## Migrating from a hand-written CSS block

Move the values into the plugin's settings and delete the logo rules from your custom CSS. The plugin
generates the equivalent rules itself, and serves them early enough that the splash logo no longer
flashes.

One fix worth mentioning if you are porting a hand-written block: the commonly shared version of this
snippet sets `padding-left: var(--logoBreite)` inside the mobile media query while only ever defining
`--logoGroesse`. That reference resolves to nothing. The plugin uses a single `--customlogo-size`
property for both.

## Security

Every administrator-supplied value is escaped before it reaches the page:

- Text and URLs going into CSS are escaped as CSS strings, including `<` and `>`, so a value cannot
  close the `<style>` element.
- Bare CSS values such as lengths and colours are validated against an allowlist and fall back to
  their defaults if they contain anything that could terminate a declaration.
- Values going into HTML attributes are HTML-encoded.

Upload and delete endpoints require the `RequiresElevation` policy, the same privilege level as the
rest of the dashboard.

## Compatibility

Built against the **Jellyfin 12.0** plugin ABI (`targetAbi 12.0.0.0`, .NET 10). This is a hard
cutover: a build against 12.0.0 does not load on a 10.11.x server, because the referenced
assemblies are versioned 12.0.0.0 there and the plugin loader falls back to whatever the server
itself ships for these two packages. 10.11.x users should stay on `1.0.0.5`, the last release built
against 10.11; it remains available from the manifest and from GitHub releases.

`Jellyfin.Controller` / `Jellyfin.Model` are pinned to the stable **`12.0.0`** packages, published to
nuget.org with the 12.0 release. Builds up to and including 1.0.0.7 were pinned to `12.0.0-rcrc3`
instead, because no stable package existed yet; that pin is gone. The change is a build-hygiene one
only, not a compatibility fix: package version and runtime ABI are unrelated numbers, and every 12.0
package — `rcrc3` and stable alike — carries `AssemblyVersion("12.0.0")`, so binaries built against
the release candidate load on the final release unchanged.

Checked against the final **Jellyfin 12.0** release (server and `jellyfin-web`), plus the three
release candidates it was originally ported against. Everything this plugin touches is unchanged
between them: `ServerButton.tsx`, `libraryMenu.js`, `librarybrowser.scss` and `dashboard.scss` are
byte-identical, `Startup.cs` and `ApiApplicationBuilderExtensions.cs` are byte-identical, and MUI is
still pinned to 6.5.0. `MediaBrowser.Controller`'s public surface lost eight members over the same
span (`ISessionManager` and `ILibraryManager` overloads), none of which this plugin calls.

| What the plugin needs | State in 12.0 |
| --- | --- |
| `IPluginServiceRegistrator` | Unchanged signature |
| Plugin services registered during `ConfigureServices` | Unchanged (`Program.cs` calls `appHost.Init`), so the `IStartupFilter` still lands in the container ASP.NET Core reads |
| `/web` served by `UseStaticFiles` over a `PhysicalFileProvider` | Unchanged, including the `index.html` no-cache handling |
| `index.html` carrying `.splashLogo` and the icon links | Unchanged |
| `libraryMenu.js` applying both header logo classes | Unchanged, so the two-class selector still wins |
| `.splashLogo`, `.pageTitleWithLogo` | Unchanged CSS, see caveats below |
| `.adminDrawerLogo` | Still styled in `dashboard.scss`, but no longer rendered. The drawer logo is now an `<img>` in `DrawerHeaderLink`, see [Notes on specific targets](#notes-on-specific-targets) |
| `PluginPageInfo.EnableInMainMenu` | Unchanged |
| `Policies.RequiresElevation` | Unchanged |
| Preview image `?api_key=` query parameter | **Rejected.** A new `EnableLegacyAuthorization` server setting defaults to off and a startup migration forces it off on upgrade; only `?ApiKey=` (and the `Authorization` header) is accepted unconditionally. Fixed by switching the config page's preview request to `ApiKey`. |

There is still no native web-file transformation API in 12.0.0, so `IStartupFilter` remains the way
to do this.

### The header moved behind a hidden legacy view

`jellyfin-web` 12 ships a new default UI ("Modern" layout, React/MUI-based). It still renders the
classic `.pageTitle`/`.pageTitleWithLogo`/`.pageTitleWithDefaultLogo` header and `libraryMenu.js`
still applies both classes exactly as before, so the plugin's existing selector still wins on CSS
specificity — the catch is that the element carrying those classes sits inside a container the
client itself sets to `display:none` whenever the Modern layout is active, which is the default, and
on every `/dashboard` route. It stays visible only in the TV layout, or when a user has explicitly
switched to the "Desktop (Legacy)"/"Mobile (Legacy)" layout in their display preferences.

In its place, Modern renders a plain MUI `Button` with a plain `<img>` as its `startIcon` and the
server name as its own text, carrying no Jellyfin-specific class. The plugin now also targets that
button through MUI's own stable global class names (`.MuiButton-startIcon img` for the logo, and
`.MuiButton-root:has(.MuiButton-startIcon img)` to collapse the button's native text before supplying
a replacement via `::after`, same as the legacy header). This is verified collision-free: across the
whole web client, the server logo is the only place that passes a literal `<img>` as a button's start
icon, everywhere else passes an SVG icon component. It relies on `:has()`, supported by every
evergreen browser since 2023; on anything older the two rules simply do not match and the native
button is left alone.

The button's text is a bare DOM text node next to the icon with no element around it to select. It is
removed by zeroing the button's own `font-size`, which is the only way to take away its *width*:
`color: transparent`, used until 1.0.0.6, hid the text but left the full run standing, so the
`::after` replacement began behind an invisible block as wide as the server name and ended up far to
the right of the logo. A zero font size collapses it outright, and the replacement text then sits
directly beside the logo. Nothing is forced to a colour either, so an empty colour field leaves the
header text in the web client's own colour rather than in a colour the plugin picked, which matters
for the light themes a hard-coded `#fff` was nearly invisible against.

Two things follow from the zeroed font-size, both handled in the same block:

- The `::after` cannot use `em`, since it would resolve against the zeroed parent and render nothing.
  The configured text height is emitted a second time as `--customlogo-modern-text-size`, with `em`
  (and its percentage spelling) rewritten to `rem`; absolute and already root-relative lengths are
  passed through. With no text height configured, the `::after` falls back to `0.9375rem`, MUI's own
  size for a large text button, so the replacement matches what the button drew before.
- The logo is not affected. MUI gives a large button's icon child an explicit `font-size: 22px`
  (`commonIconStyles` in `@mui/material` 6.5.0, the version jellyfin-web pins), so the `max-height:
  1.25em` that `ServerButton` sets inline on the `<img>` resolves against that, not against the
  button. The plugin restates the same 22px on `.MuiButton-startIcon img` purely as a safety net: it
  is the less specific of the two rules and never wins while MUI's own rule exists.

Every finding in this section was re-checked against the final 12.0 release and holds unchanged. The
`.MuiButton-startIcon img` selector in particular is still collision-free: `ServerButton` remains the
only place in the whole web client that passes a literal `<img>` as a button's start icon.

## Building

Requires the [.NET 10 SDK][dotnet].

```bash
dotnet build Jellyfin.Plugin.CustomLogo.sln --configuration Release
```

The plugin assembly lands in `Jellyfin.Plugin.CustomLogo/bin/Release/net10.0/`. Copy
`Jellyfin.Plugin.CustomLogo.dll` into a folder under your server's `plugins/` directory and restart.

Only `Jellyfin.Plugin.CustomLogo.dll` ships in the release zip: the Jellyfin and ASP.NET Core
assemblies are provided by the server at runtime.

## Releasing

Changelog entries are shown to users inside Jellyfin, so keep them to what changes about the plugin
itself. Repository and build changes (workflows, packaging, documentation) belong in the commit
history rather than in the catalog.

1. Add a section for the new version at the top of [CHANGELOG.md](CHANGELOG.md), using the same
   four-part version you are about to tag:

   ```markdown
   ## 1.0.0.3

   **Fixed**

   - ...
   ```

2. Commit it, then tag and push:

   ```bash
   git tag v1.0.0.3
   git push origin v1.0.0.3
   ```

The workflow builds the plugin, extracts that changelog section, publishes a GitHub release with the
zip attached and the section as the release body, then appends the version, its MD5 checksum and the
same changelog to `manifest.json` and commits that back to `main`. Only after that does the repository
URL actually offer something installable.

If no matching section exists the release still succeeds, but the changelog falls back to a bare
`Release x.y.z.` stub and the job log carries a warning. Jellyfin renders the changelog as Markdown,
so headings and lists work in the plugin catalog.

Wait for the build workflow to go green before tagging; otherwise the release workflow fails on the
same error and you end up with a tag and no release.

[startupfilter]: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/startup#extend-startup-with-startup-filters
[filetransformation]: https://github.com/IAmParadox27/jellyfin-plugin-file-transformation
[mediabar]: https://github.com/IAmParadox27/jellyfin-plugin-media-bar
[dotnet]: https://dotnet.microsoft.com/download
