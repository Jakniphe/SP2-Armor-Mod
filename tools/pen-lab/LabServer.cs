using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PenLab
{
    // A small web server on this computer only: the page, and the one call it makes (run a test).
    internal static class LabServer
    {
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
        };

        private static int Main(string[] args)
        {
            string url = Environment.GetEnvironmentVariable("PENLAB_URL") ?? "http://localhost:5058";
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.UseUrls(url);
            WebApplication app = builder.Build();

            app.MapGet("/", () => Results.Content(Page(), "text/html; charset=utf-8"));
            app.MapPost("/api/test", async (HttpContext context) =>
            {
                TestRequest request = await JsonSerializer.DeserializeAsync<TestRequest>(context.Request.Body, Json) ?? new TestRequest();
                TestResult result = Engine.Run(request);
                context.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(context.Response.Body, result, Json);
            });

            app.Start();
            Console.WriteLine("Pen lab: " + url + "  (Ctrl+C to stop)");
            if (Array.IndexOf(args, "--no-browser") < 0)
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            }
            app.WaitForShutdown();
            return 0;
        }

        private static string Page()
        {
            using (Stream stream = typeof(LabServer).Assembly.GetManifestResourceStream("index.html"))
            using (StreamReader reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }
    }
}
