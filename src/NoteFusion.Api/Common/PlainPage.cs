using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace NoteFusion.Api.Common;

/// <summary>A button on a <see cref="PlainPage"/>: a form that POSTs back to this API.</summary>
/// <param name="Secondary">Drawn as the quieter of two.</param>
public sealed record PlainPageButton(string Label, string Action, bool Secondary = false);

/// <summary>
/// The small pages a link in an email opens (unsubscribe, an admin's security answers): plain HTML, nothing loaded or run,
/// each button a form posting back here. The link itself only asks, as mail scanners open every link in an email.
/// </summary>
public static class PlainPage
{
    /// <summary>Nothing loads or runs on the page; its forms may post back here.</summary>
    public const string Policy =
        "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";

    public static ContentResult Render(HttpResponse response, int status, string heading, IEnumerable<string> paragraphs, params PlainPageButton[] buttons)
    {
        response.Headers.ContentSecurityPolicy = Policy;
        response.Headers.CacheControl = "no-store";
        var text = string.Concat(paragraphs.Select(p => $"<p>{WebUtility.HtmlEncode(p)}</p>"));
        var forms = string.Concat(buttons.Select(b =>
            $"<form method=\"post\" action=\"{WebUtility.HtmlEncode(b.Action)}\"><button type=\"submit\"{(b.Secondary ? " class=\"quiet\"" : "")}>{WebUtility.HtmlEncode(b.Label)}</button></form>"));
        return new ContentResult
        {
            StatusCode = status,
            ContentType = "text/html; charset=utf-8",
            Content = $$"""
                <!DOCTYPE html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <meta name="viewport" content="width=device-width,initial-scale=1" />
                  <meta name="robots" content="noindex" />
                  <title>{{WebUtility.HtmlEncode(heading)}} · NoteFusion</title>
                  <style>
                    body { margin: 0; background: #f4f7fc; color: #0f172a; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; }
                    main { max-width: 480px; margin: 12vh auto 0; padding: 32px 24px; background: #fff; border: 1px solid #e2e8f0; border-radius: 16px; }
                    h1 { font-size: 22px; margin: 0 0 12px; }
                    p { color: #5d6d82; line-height: 1.6; margin: 0 0 16px; }
                    a { color: #2563eb; }
                    button { min-height: 48px; padding: 0 20px; margin: 0 0 16px; border: 0; border-radius: 10px; background: #2563eb; color: #fff; font: inherit; font-weight: 600; font-size: 16px; cursor: pointer; }
                    button.quiet { background: transparent; color: #0f172a; border: 1px solid #cbd5e1; }
                    @media (prefers-color-scheme: dark) {
                      body { background: #09090b; color: #f1f5f9; }
                      main { background: #18181b; border-color: #27272a; }
                      p { color: #a1a1aa; }
                      a { color: #60a5fa; }
                      button.quiet { color: #f1f5f9; border-color: #3f3f46; }
                    }
                  </style>
                </head>
                <body>
                  <main>
                    <h1>{{WebUtility.HtmlEncode(heading)}}</h1>
                    {{text}}
                    {{forms}}
                    <p><a href="https://notefusion.studio">notefusion.studio</a></p>
                  </main>
                </body>
                </html>
                """,
        };
    }
}
