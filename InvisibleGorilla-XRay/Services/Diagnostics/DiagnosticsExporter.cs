using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using InvisibleGorillaXRay.Core;
using CoreDirectory = InvisibleGorillaXRay.Values.Directory;

namespace InvisibleGorillaXRay.Services.Diagnostics
{
    /// <summary>
    /// Collects everything a maintainer needs to debug a report, without the user's secrets:
    /// app/OS/core versions, settings with credentials stripped, and the tail of every log.
    /// Configs, cookies and keys are never included.
    /// </summary>
    public static class DiagnosticsExporter
    {
        private const int LogTailLines = 500;

        public static string Export(string rootDirectory, string outputDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("rootDirectory is required", nameof(rootDirectory));

            string root = System.IO.Path.GetFullPath(rootDirectory);
            string target = string.IsNullOrWhiteSpace(outputDirectory)
                ? root
                : System.IO.Path.GetFullPath(outputDirectory);
            Directory.CreateDirectory(target);

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string archivePath = System.IO.Path.Combine(target, $"igxray-diagnostics-{stamp}.zip");
            if (System.IO.File.Exists(archivePath))
                System.IO.File.Delete(archivePath);

            using (FileStream stream = new(archivePath, FileMode.CreateNew))
            using (ZipArchive archive = new(stream, ZipArchiveMode.Create))
            {
                WriteText(archive, "summary.txt", BuildSummary(root));
                WriteText(archive, "settings-sanitized.json", BuildSanitizedSettings(root));

                foreach (string logFile in EnumerateLogs(root))
                {
                    string name = System.IO.Path.GetFileName(logFile);
                    WriteText(archive, $"logs/{name}", ReadTail(logFile, LogTailLines));
                }
            }

            InvisibleGorillaXRay.Core.DiagnosticLog.Write("DiagnosticsExporter", $"Diagnostics written to {archivePath}");
            return archivePath;
        }

        private static string BuildSummary(string root)
        {
            StringBuilder builder = new();
            builder.AppendLine("Invisible Gorilla XRay diagnostics");
            builder.AppendLine($"created: {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
            builder.AppendLine($"app: {typeof(DiagnosticsExporter).Assembly.GetName().Version}");
            builder.AppendLine($"os: {Environment.OSVersion} ({Environment.ProcessorCount} cores)");
            builder.AppendLine($"runtime: {Environment.Version}");
            builder.AppendLine($"root: {root}");
            builder.AppendLine($"mobile-profile: {false}");
            builder.AppendLine($"udp-enabled: {false}");
            return builder.ToString();
        }

        private static string BuildSanitizedSettings(string root)
        {
            string settingsPath = System.IO.Path.Combine(root, "Settings.json");
            if (!System.IO.File.Exists(settingsPath))
                return "{}";

            try
            {
                JObject settings = JObject.Parse(System.IO.File.ReadAllText(settingsPath));

                // Anything that can authenticate or identify a subscription stays out.
                foreach (string key in new[]
                {
                    "Secrets", "Configs", "AccessToken", "Cookies", "OpenFlux", "OpenFluxProfiles",
                    "TorProfiles", "Goida", "AppRules", "AppRuleTemplates", "AppRuleTemplateBindings"
                })
                {
                    settings.Remove(key);
                }

                return settings.ToString(Newtonsoft.Json.Formatting.Indented);
            }
            catch (Exception ex)
            {
                InvisibleGorillaXRay.Core.DiagnosticLog.WriteException("DiagnosticsExporter.Settings", ex);
                return "{\"error\":\"settings could not be parsed\"}";
            }
        }

        private static IEnumerable<string> EnumerateLogs(string root)
        {
            string logsDirectory = System.IO.Path.Combine(root, "Logs");
            if (!Directory.Exists(logsDirectory))
                yield break;

            foreach (string file in Directory.GetFiles(logsDirectory))
                yield return file;
        }

        private static string ReadTail(string path, int lines)
        {
            try
            {
                Queue<string> tail = new(lines);
                foreach (string line in System.IO.File.ReadLines(path))
                {
                    if (tail.Count == lines)
                        tail.Dequeue();
                    tail.Enqueue(line);
                }

                return string.Join(Environment.NewLine, tail);
            }
            catch (Exception ex)
            {
                InvisibleGorillaXRay.Core.DiagnosticLog.WriteException("DiagnosticsExporter.ReadTail", ex);
                return string.Empty;
            }
        }

        private static void WriteText(ZipArchive archive, string entryName, string content)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using StreamWriter writer = new(entry.Open(), new UTF8Encoding(false));
            writer.Write(content ?? string.Empty);
        }
    }
}