using System;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.CustomLogo.Configuration;

namespace Jellyfin.Plugin.CustomLogo.Injection;

/// <summary>
/// Builds the stylesheet that is injected into the served <c>index.html</c>.
/// </summary>
/// <remarks>
/// The generated CSS mirrors the hand written custom-CSS block this plugin replaces, but every
/// value is driven by the plugin configuration and every user supplied value is escaped so that it
/// cannot break out of the CSS string, the rule block, or the surrounding <c>&lt;style&gt;</c> element.
/// </remarks>
internal static class CustomCssBuilder
{
    /// <summary>
    /// Selector for the header title element. Both classes are always applied together by
    /// jellyfin-web, so matching both wins over the web client's own single-class rules regardless
    /// of stylesheet order.
    /// </summary>
    private const string HeaderSelector = ".pageTitleWithDefaultLogo.pageTitleWithLogo";

    /// <summary>
    /// Horizontal space reserved for the logo, overridable for wide logos. Falls back to the web
    /// client's own header height when no logo height is configured.
    /// </summary>
    private const string TextOffset = "var(--customlogo-text-offset,var(--customlogo-size,1.7em))";

    /// <summary>
    /// Selector for the logo image inside jellyfin-web 12's React/MUI toolbar button. That button
    /// replaces <see cref="HeaderSelector"/> as the visible header whenever the web client's default
    /// layout ("Modern") is active or a dashboard page is open; <see cref="HeaderSelector"/> itself is
    /// then present but hidden. The button carries no Jellyfin-specific class, so this targets MUI's
    /// own stable global class name instead. It cannot match anything else: across the whole web
    /// client, the server logo is the only place that passes a literal &lt;img&gt; as a button's start
    /// icon, everywhere else passes an SVG icon component.
    /// </summary>
    private const string ModernHeaderIconSelector = ".MuiButton-startIcon img";

    /// <summary>
    /// Selector for the server logo in jellyfin-web's React/MUI drawer header, shown at the top of the
    /// dashboard side drawer and of the default layout's main menu. Like <see cref="ModernHeaderIconSelector"/>
    /// it carries no Jellyfin-specific class, so it targets MUI's stable global class name: the logo is
    /// the only &lt;img&gt; passed as a list item icon anywhere in the web client.
    /// </summary>
    private const string DrawerHeaderIconSelector = ".MuiListItemIcon-root>img";

    /// <summary>
    /// Selector for the button element itself, used to hide its own text before <c>::after</c> can
    /// supply a replacement. See <see cref="ModernHeaderIconSelector"/>.
    /// </summary>
    private const string ModernHeaderButtonSelector = ".MuiButton-root:has(.MuiButton-startIcon img)";

    /// <summary>
    /// Selector for the wrapper MUI puts around the logo inside the header button. Used only to take
    /// away the gap it reserves between the icon and the button's text, for the modes that leave no
    /// text to reserve it for. Scoped through <see cref="ModernHeaderButtonSelector"/> so it cannot
    /// reach the icon of any other button in the web client.
    /// </summary>
    private const string ModernHeaderIconWrapperSelector = ModernHeaderButtonSelector + " .MuiButton-startIcon";

    /// <summary>
    /// Size the modern header text falls back to when no text height is configured. The button is a
    /// large MUI text button and <c>jellyfin-web</c> overrides nothing about its typography, so this
    /// is MUI's own size for it. It has to be restated as an absolute length because the button's own
    /// font size is zeroed, see <see cref="Build"/>.
    /// </summary>
    private const string ModernTextSize = "0.9375rem";

    /// <summary>
    /// Font size MUI gives the icon inside a large button. Restated only as a safety net: the icon's
    /// height is capped in em, so it must never inherit the zeroed font size of the button. MUI's own
    /// rule for the icon is more specific than <see cref="ModernHeaderIconSelector"/> and keeps
    /// winning while it exists. It is also what an em would resolve against here, which is why a
    /// configured logo height is restated root-relative instead of being passed through.
    /// </summary>
    private const string ModernIconFontSize = "22px";

    /// <summary>
    /// Builds the stylesheet for the supplied configuration.
    /// </summary>
    /// <param name="config">The plugin configuration.</param>
    /// <param name="logoUrl">The resolved logo URL (external URL or <c>data:</c> URI), or <c>null</c> when none is configured.</param>
    /// <returns>The stylesheet, or an empty string when there is nothing to inject.</returns>
    public static string Build(PluginConfiguration config, string? logoUrl)
    {
        var hasLogo = !string.IsNullOrEmpty(logoUrl);
        var splash = config.IsSplashLogoEnabled() && hasLogo;
        var header = config.IsHeaderLogoEnabled();
        var drawer = config.IsDrawerLogoEnabled() && hasLogo;

        // "My custom text" with the text field left empty has nothing to draw, so it means the same
        // as "Default text": leave the header as the web client renders it.
        var textMode = config.HeaderTextMode;
        if (textMode == HeaderTextKind.Custom && string.IsNullOrEmpty(config.HeaderText))
        {
            textMode = HeaderTextKind.Default;
        }

        var customText = header && textMode == HeaderTextKind.Custom;
        var noText = header && textMode == HeaderTextKind.None;

        // Whether the plugin brands the header at all. "Default text" on its own is not branding: it
        // is the instruction to leave the text alone, so it only ever rides along with a logo.
        var brandedHeader = header && (hasLogo || customText || noText);

        // Only the modern header has text of its own to take away, and "No text" already takes it
        // away at every width, so the narrow-screen rule is for the other two modes. Hanging it off
        // brandedHeader rather than off the toggle alone is what keeps a fresh install silent: the
        // toggle is on by default and would otherwise start hiding the server name the moment the
        // plugin is installed, before anything has been configured.
        var hideTextOnMobile = brandedHeader && !noText && config.HideHeaderTextOnMobile;

        // Nothing to do: bail out so the middleware can serve the untouched file.
        if (!splash && !drawer && !brandedHeader)
        {
            return string.Empty;
        }

        // An empty appearance field means "leave it to Jellyfin": the declaration is skipped
        // entirely, so the web client's own value applies instead of a value of the plugin's choosing.
        var logoSize = OptionalCssLength(config.HeaderLogoSize);
        var drawerSize = drawer ? OptionalCssLength(config.DrawerLogoSize) : null;
        var textSize = OptionalCssLength(config.HeaderTextFontSize);
        var textColor = OptionalCssValue(config.HeaderTextColor);
        var textWeight = OptionalCssValue(config.HeaderTextFontWeight);

        var sb = new StringBuilder(1024);

        // Custom properties, so the values stay inspectable and overridable by further custom CSS.
        sb.Append(":root{");
        if (hasLogo)
        {
            sb.Append("--customlogo-image:url(\"").Append(EscapeCssString(logoUrl!)).Append("\");");
        }

        if (customText)
        {
            sb.Append("--customlogo-header-text:\"").Append(EscapeCssString(config.HeaderText)).Append("\";");

            if (textSize is not null)
            {
                sb.Append("--customlogo-text-size:").Append(textSize).Append(';')
                  .Append("--customlogo-modern-text-size:").Append(ToRootRelativeLength(textSize)).Append(';');
            }
        }

        if (logoSize is not null)
        {
            sb.Append("--customlogo-size:").Append(logoSize).Append(';')
              .Append("--customlogo-modern-size:").Append(ToRootRelativeLength(logoSize)).Append(';');
        }

        if (drawerSize is not null)
        {
            // Root relative for the same reason as the modern header: the number should mean the
            // same size wherever it is applied, whatever font size the drawer happens to inherit.
            sb.Append("--customlogo-drawer-size:").Append(ToRootRelativeLength(drawerSize)).Append(';');
        }

        sb.Append('}');

        if (splash)
        {
            sb.Append(".splashLogo{background-image:var(--customlogo-image)!important;}");
        }

        if (brandedHeader)
        {
            if (hasLogo || customText)
            {
                // jellyfin-web always applies .pageTitleWithLogo together with .pageTitleWithDefaultLogo,
                // so matching both gives two-class specificity. That deliberately beats the web client's
                // own .pageTitle (height) and .pageTitleWithLogo (width) rules no matter which order the
                // stylesheets end up in: with code splitting, bundle CSS can be inserted at runtime and
                // therefore *after* this block. Relying on document order here previously left the box at
                // the stock 1.7em, which clipped the logo top and bottom and squashed the header text.
                sb.Append(HeaderSelector).Append('{');

                if (hasLogo)
                {
                    // Only the image is forced: themes set background-image on .pageTitleWithDefaultLogo
                    // and are applied after page load, so that one declaration has to win outright.
                    // Sizing to 100% of the box means the logo can never overflow and get clipped.
                    sb.Append("background-image:var(--customlogo-image)!important;")
                      .Append("background-size:auto 100%;")
                      .Append("background-position:left center;")
                      .Append("background-repeat:no-repeat;");
                }

                sb.Append("display:flex;")
                  .Append("align-items:center;")
                  .Append("width:auto;")
                  .Append("overflow:visible;");

                if (logoSize is not null)
                {
                    sb.Append("height:var(--customlogo-size);");
                }

                // Reserve space for the logo so the ::after text sits next to it rather than on top of
                // it. Wide (banner style) logos can widen the gap via --customlogo-text-offset. Without
                // a custom text the box is exactly the logo: the classic header draws no text of its
                // own, since libraryMenu.js empties the element before applying the logo classes.
                sb.Append("padding-left:")
                  .Append(customText ? "calc(" + TextOffset + " + 0.5em)" : TextOffset)
                  .Append(";}");
            }

            if (customText)
            {
                sb.Append(HeaderSelector).Append("::after{")
                  .Append("content:var(--customlogo-header-text);")
                  .Append("line-height:1;")
                  .Append("white-space:nowrap;");

                if (textSize is not null)
                {
                    sb.Append("font-size:var(--customlogo-text-size);");
                }

                if (textColor is not null)
                {
                    sb.Append("color:").Append(textColor).Append(';');
                }

                if (textWeight is not null)
                {
                    sb.Append("font-weight:").Append(textWeight).Append(';');
                }

                sb.Append('}');
            }

            if (hasLogo)
            {
                sb.Append(".layout-tv .pageTitleWithDefaultLogo{background-image:var(--customlogo-image)!important;}")
                  .Append(ModernHeaderIconSelector).Append("{content:var(--customlogo-image)!important;")

                  // ServerButton caps the icon inline at max-height and max-width 1.25em, a square
                  // sized for Jellyfin's own square icon. Any wider logo is squeezed into that square
                  // and comes out a fraction of its height, which is what made replacements look tiny
                  // here while the classic header drew them correctly. Releasing the width cap is
                  // exactly what that header has always done with background-size:auto 100%: the logo
                  // keeps its aspect ratio and follows whatever height applies. It takes !important,
                  // since the cap is an inline style and only an important author rule outranks one.
                  .Append("max-width:none!important;");

                if (logoSize is not null)
                {
                    // Without this the height field did nothing at all in the default ("Modern")
                    // layout: it only ever sized the classic header's box. Stated root-relative for
                    // the same reason as the text height, since em here resolves against the 22px MUI
                    // gives the icon rather than against the header, and one number would otherwise
                    // mean two different sizes in the two layouts.
                    sb.Append("max-height:var(--customlogo-modern-size)!important;");
                }

                sb.Append('}');
            }

            if (customText || noText)
            {
                // The modern header button's own text is a bare text node next to the icon, with no
                // element around it to select. Zeroing the button's font size both hides it and,
                // unlike making it transparent, collapses it to no width. Width is the point: a
                // transparent text node still reserves its full run, so a replacement drawn by
                // ::after would begin only behind it, stranded far to the right of the logo, and
                // "No text" would leave a hole exactly as wide as the server name.
                //
                // The zero font size is inherited, so anything drawn in its place has to be sized in
                // a unit that does not resolve against it; see the ::after block below. The icon is
                // unaffected, since MUI gives it a font size of its own, and ModernIconFontSize backs
                // that up.
                sb.Append(ModernHeaderButtonSelector).Append("{font-size:0!important;}")
                  .Append(ModernHeaderIconSelector).Append("{font-size:").Append(ModernIconFontSize).Append(";}");
            }

            if (noText)
            {
                // Nothing is drawn in the text's place, so the gap MUI reserves between the icon and
                // that text goes as well. What is left is the logo and the button's own padding, so
                // the whole click target is logo rather than logo plus an empty run beside it.
                sb.Append(ModernHeaderIconWrapperSelector).Append("{margin-left:0;margin-right:0;}");
            }

            if (customText)
            {
                // Nothing here is forced to a colour of the plugin's choosing either, so with the
                // colour field empty the text is drawn in the web client's own colour, whatever the
                // active theme. An em value would resolve against the zeroed font size above and
                // render nothing at all, which is why the size comes from --customlogo-modern-text-size.
                sb.Append(ModernHeaderButtonSelector).Append("::after{")
                  .Append("content:var(--customlogo-header-text);")
                  .Append("font-size:var(--customlogo-modern-text-size,").Append(ModernTextSize).Append(");")
                  .Append("line-height:1;")
                  .Append("white-space:nowrap;");

                if (textColor is not null)
                {
                    sb.Append("color:").Append(textColor).Append(';');
                }

                if (textWeight is not null)
                {
                    sb.Append("font-weight:").Append(textWeight).Append(';');
                }

                sb.Append('}');
            }

            if (hideTextOnMobile)
            {
                // On narrow viewports drop the text and shrink the header back to just the logo,
                // matching the web client's own narrow layout.
                sb.Append("@media (max-width:50em){");

                if (customText)
                {
                    sb.Append(HeaderSelector).Append("{padding-left:").Append(TextOffset).Append(";}")
                      .Append(HeaderSelector).Append("::after{display:none;}")
                      .Append(ModernHeaderButtonSelector).Append("::after{display:none;}");
                }
                else
                {
                    // Default text: there is no replacement of ours to hide, so the web client's own
                    // text is collapsed here the same way "No text" collapses it at every width. The
                    // classic header needs nothing, having no text of its own to begin with.
                    sb.Append(ModernHeaderButtonSelector).Append("{font-size:0!important;}")
                      .Append(ModernHeaderIconSelector).Append("{font-size:").Append(ModernIconFontSize).Append(";}");
                }

                sb.Append(ModernHeaderIconWrapperSelector).Append("{margin-left:0;margin-right:0;}")
                  .Append('}');
            }
        }

        if (drawer)
        {
            // .adminDrawerLogo is the legacy dashboard drawer. Current jellyfin-web renders the drawer
            // header (dashboard side drawer and the default layout's main menu) through a React/MUI list
            // item instead, whose icon slot holds the server logo as a plain <img>. Every other list item
            // icon in the web client is an SVG component, so the logo is the only <img> it can match.
            sb.Append(".adminDrawerLogo img,").Append(DrawerHeaderIconSelector)
              .Append("{content:var(--customlogo-image);}");

            // The drawer header sets its logo to height:2.5rem through an emotion class and leaves the
            // width to follow the image. Only the height is replaced, so the logo keeps its shape.
            if (drawerSize is not null)
            {
                sb.Append(DrawerHeaderIconSelector).Append("{height:var(--customlogo-drawer-size)!important;}");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Escapes a value for use inside a double quoted CSS string.
    /// </summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The escaped value.</returns>
    private static string EscapeCssString(string value)
    {
        var sb = new StringBuilder(value.Length + 16);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '"':
                    sb.Append("\\\"");
                    break;

                // Escaped as CSS character escapes so a value can never close the <style> element.
                case '<':
                    sb.Append("\\00003c");
                    break;
                case '>':
                    sb.Append("\\00003e");
                    break;
                case '\r':
                case '\n':
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Validates an optional CSS length.
    /// </summary>
    /// <param name="value">The configured value.</param>
    /// <returns>
    /// The sanitized length, or <c>null</c> when the field was left empty, meaning the declaration
    /// should be omitted so that Jellyfin's own value applies.
    /// </returns>
    private static string? OptionalCssLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // An unusable value sanitizes to empty, which must also be dropped rather than emitted.
        var sanitized = SanitizeCssLength(value, string.Empty);
        return sanitized.Length == 0 ? null : sanitized;
    }

    /// <summary>
    /// Validates an optional bare CSS value such as a colour or font weight.
    /// </summary>
    /// <param name="value">The configured value.</param>
    /// <returns>
    /// The sanitized value, or <c>null</c> when the field was left empty or the value was unusable,
    /// meaning the declaration should be omitted so that Jellyfin's own value applies.
    /// </returns>
    private static string? OptionalCssValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var sanitized = SanitizeCssValue(value, string.Empty);
        return sanitized.Length == 0 ? null : sanitized;
    }

    /// <summary>
    /// Validates a CSS length, treating a value with no unit as <c>em</c>.
    /// </summary>
    /// <remarks>
    /// Administrators reasonably think of these settings as plain numbers and type "2" rather than
    /// "2em". A unitless number is not a valid length, so the browser would drop the whole
    /// declaration and the setting would appear to do nothing. Assuming <c>em</c> keeps that from
    /// being a silent failure.
    /// </remarks>
    /// <param name="value">The configured value.</param>
    /// <param name="fallback">The value to use when <paramref name="value"/> is unusable.</param>
    /// <returns>A safe CSS length.</returns>
    private static string SanitizeCssLength(string? value, string fallback)
    {
        var sanitized = SanitizeCssValue(value, fallback);
        return IsUnitlessNumber(sanitized) ? sanitized + "em" : sanitized;
    }

    /// <summary>
    /// Restates a font relative length against the document root, so that it survives on an element
    /// whose inherited font size is zero.
    /// </summary>
    /// <remarks>
    /// The modern header collapses the button's native text by zeroing the button's font size, and
    /// <c>em</c> resolves against exactly that font size: a configured height of <c>1.8em</c> would
    /// compute to zero there and the header text would disappear. <c>em</c> and its percentage
    /// spelling are therefore converted to <c>rem</c>, which is relative to the root instead. The two
    /// differ only by the root font size against which the number is read, so a value keeps meaning
    /// very nearly what it means in the classic header. Lengths that are already absolute or root
    /// relative are handed through untouched.
    /// </remarks>
    /// <param name="value">A sanitized CSS length, as returned by <see cref="OptionalCssLength"/>.</param>
    /// <returns>A length that does not depend on the inherited font size.</returns>
    private static string ToRootRelativeLength(string value)
    {
        if (value.EndsWith('%'))
        {
            return double.TryParse(value[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                ? (percent / 100).ToString(CultureInfo.InvariantCulture) + "rem"
                : value;
        }

        var em = value.EndsWith("em", StringComparison.OrdinalIgnoreCase)
            && !value.EndsWith("rem", StringComparison.OrdinalIgnoreCase);

        return em ? value[..^2] + "rem" : value;
    }

    /// <summary>
    /// Determines whether a value is a plain number with no unit attached.
    /// </summary>
    /// <param name="value">The value to test.</param>
    /// <returns><c>true</c> when the value consists only of digits and at most one decimal point.</returns>
    private static bool IsUnitlessNumber(string value)
    {
        var seenDigit = false;
        var seenDot = false;

        foreach (var c in value)
        {
            if (char.IsAsciiDigit(c))
            {
                seenDigit = true;
            }
            else if (c == '.' && !seenDot)
            {
                seenDot = true;
            }
            else
            {
                return false;
            }
        }

        return seenDigit;
    }

    /// <summary>
    /// Validates a bare CSS value such as a length or colour, falling back when it contains
    /// anything that could terminate the declaration or the rule block.
    /// </summary>
    /// <param name="value">The configured value.</param>
    /// <param name="fallback">The value to use when <paramref name="value"/> is unusable.</param>
    /// <returns>A safe CSS value.</returns>
    private static string SanitizeCssValue(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var trimmed = value.Trim();
        foreach (var c in trimmed)
        {
            var allowed = char.IsAsciiLetterOrDigit(c)
                || c is '.' or ',' or '%' or '#' or '(' or ')' or '-' or '+' or '*' or '/' or ' ' or '_';
            if (!allowed)
            {
                return fallback;
            }
        }

        return trimmed;
    }
}
