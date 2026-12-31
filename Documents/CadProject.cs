using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace HB.Documents;

public sealed record CadResult(bool Success, string? OutputPath, string Errors, string Warnings);

/// <summary>
/// The 3D design template: parametric models written in OpenSCAD in the workspace folder,
/// compiled to a mesh with the OpenSCAD installed on the machine and shown in the preview's
/// 3D viewer. A folder without a model starts from the files in <see cref="TemplateFolder"/>.
/// </summary>
public static class CadProject
{
    /// <summary>The files a new design starts from: main.scad (a parametric case) and view_opengl.py (a native OpenGL viewer).</summary>
    public static string TemplateFolder { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "cad-template");

    /// <summary>Compiled meshes go here, next to the model, to keep the folder clean.</summary>
    public const string BuildFolderName = ".cad-build";

    /// <summary>The name of the native OpenGL viewer script in the template.</summary>
    public const string OpenGlViewer = "view_opengl.py";

    /// <summary>Mesh files the preview's 3D viewer can show as they are.</summary>
    public static readonly string[] MeshExtensions = [".stl", ".obj"];

    /// <summary>What a model can be exported as, as the file dialog filter and OpenSCAD's extensions.</summary>
    public const string ExportFilter =
        "STL mesh, for slicers (*.stl)|*.stl|3MF, for slicers and Windows 3D Viewer (*.3mf)|*.3mf|OBJ mesh (*.obj)|*.obj|" +
        "OFF mesh (*.off)|*.off|CSG tree, OpenSCAD's own (*.csg)|*.csg";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    public static bool IsModelFile(string path) => Path.GetExtension(path).Equals(".scad", StringComparison.OrdinalIgnoreCase);

    public static bool IsMeshFile(string path) => MeshExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the starter files that are missing into <paramref name="folder"/>; files already there
    /// are never touched. Returns the main model (main.scad), existing or new.
    /// </summary>
    public static string Scaffold(string folder)
    {
        Directory.CreateDirectory(folder);
        var source = new DirectoryInfo(TemplateFolder);
        if (!source.Exists) throw new DirectoryNotFoundException("The 3D design template is missing from the installation: " + source.FullName);
        foreach (var file in source.EnumerateFiles())
        {
            var destination = Path.Combine(folder, file.Name);
            if (!File.Exists(destination)) file.CopyTo(destination);
        }
        return Path.Combine(folder, "main.scad");
    }

    /// <summary>True when the folder has no model yet, so a new workspace gets the starter files.</summary>
    public static bool NeedsScaffold(string folder)
    {
        try
        {
            return !Directory.EnumerateFiles(folder).Any(IsModelFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The model to compile for a workspace: the .scad file being edited, else the model
    /// remembered (while a script or a note is open), else main.scad, else the first .scad of the folder.
    /// </summary>
    public static string? FindModel(Workspace workspace, string? openFile)
    {
        if (openFile != null && IsModelFile(openFile) && File.Exists(openFile)) return openFile;
        var remembered = workspace.Options.CadModelFile;
        if (remembered != null && File.Exists(remembered)) return remembered;
        var main = Path.Combine(workspace.Path, "main.scad");
        if (File.Exists(main)) return main;
        try
        {
            return Directory.EnumerateFiles(workspace.Path).Where(IsModelFile)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The mesh a model compiles to, in the build folder beside it.</summary>
    public static string BuiltMeshPath(string modelFile) =>
        Path.Combine(Path.GetDirectoryName(modelFile)!, BuildFolderName, Path.GetFileNameWithoutExtension(modelFile) + ".stl");

    /// <summary>A new .scad file starts as a small parametric part, in millimetres, with the usual preamble.</summary>
    public static string NewModelContent(string path)
    {
        if (!IsModelFile(path)) return "";
        var name = Path.GetFileNameWithoutExtension(path).Replace('-', ' ').Replace('_', ' ');
        return
            $"// {name}\r\n// Units: millimetres. Edit the parameters, the model is rebuilt after each change.\r\n\r\n" +
            "$fn = 64;            // smoothness of round shapes\r\n\r\n" +
            "width  = 40;\r\n" +
            "depth  = 30;\r\n" +
            "height = 20;\r\n" +
            "hole_d = 8;          // diameter of the hole\r\n\r\n" +
            "difference() {\r\n" +
            "    cube([width, depth, height], center = true);\r\n" +
            "    cylinder(h = height + 2, d = hole_d, center = true);\r\n" +
            "}\r\n";
    }

    /// <summary>Compiles the model to a binary STL in the build folder, for the viewer.</summary>
    public static Task<CadResult> CompileAsync(string modelFile) => ExportAsync(modelFile, BuiltMeshPath(modelFile));

    /// <summary>
    /// Compiles the model to <paramref name="outputFile"/>, whose extension says the format (stl,
    /// 3mf, obj, off, csg…). The messages of OpenSCAD are split into errors and warnings.
    /// </summary>
    public static async Task<CadResult> ExportAsync(string modelFile, string outputFile)
    {
        var openscad = FindOpenScad();
        if (openscad == null)
        {
            return new CadResult(false, null,
                "OpenSCAD was not found. Install it with:  winget install OpenSCAD.OpenSCAD.Nightly  (the nightly build has the fast Manifold engine), then restart HB.",
                "");
        }
        var folder = Path.GetDirectoryName(modelFile)!;
        string output;
        int exitCode;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputFile)!);
            var arguments = new StringBuilder();
            arguments.Append("-o \"").Append(outputFile).Append("\" ");
            if (Path.GetExtension(outputFile).Equals(".stl", StringComparison.OrdinalIgnoreCase)) arguments.Append("--export-format=binstl ");
            if (SupportsManifold(openscad)) arguments.Append("--backend=manifold ");
            arguments.Append('"').Append(Path.GetFileName(modelFile)).Append('"'); // relative: keeps the messages short
            (exitCode, output) = await RunAsync(openscad, arguments.ToString(), folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new CadResult(false, null, "OpenSCAD could not run: " + ex.Message, "");
        }

        var (errors, warnings) = SortMessages(output);
        if (exitCode != 0 || !File.Exists(outputFile))
            return new CadResult(false, null, errors.Length > 0 ? errors : LastLines(output), warnings);
        return new CadResult(true, outputFile, "", warnings);
    }

    /// <summary>
    /// The command line that runs a program of the folder with the model's mesh as argument, in
    /// the workspace terminal: a Python script through the launcher, an executable as it is.
    /// Null for a file that cannot be run.
    /// </summary>
    public static string? RunCommandFor(string file, string? mesh)
    {
        var argument = mesh == null ? "" : $" \"{mesh}\"";
        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".py" => $"py \"{file}\"{argument}",
            ".exe" or ".bat" or ".cmd" => $"& \"{file}\"{argument}",
            ".ps1" => $"& \"{file}\"{argument}",
            ".js" or ".mjs" => $"node \"{file}\"{argument}",
            _ => null,
        };
    }

    /// <summary>Opens the model in the OpenSCAD application itself (its own preview, customizer and console).</summary>
    public static bool OpenInOpenScad(string modelFile)
    {
        var openscad = FindOpenScad();
        if (openscad == null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(openscad, $"\"{modelFile}\"") { UseShellExecute = false });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Shows a file (an exported 3MF, say) with the program Windows has for it. Returns false when nothing could be opened.</summary>
    public static bool OpenWithWindows(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? _openscad;
    private static bool _openscadLookedUp;

    /// <summary>The OpenSCAD executable: on the PATH, or in its usual folders (the nightly build first, for its speed).</summary>
    public static string? FindOpenScad()
    {
        if (_openscadLookedUp && (_openscad == null || File.Exists(_openscad))) return _openscad;
        _openscadLookedUp = true;
        var candidates = new List<string>();
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            try { candidates.Add(Path.Combine(folder.Trim(), "openscad.exe")); }
            catch (ArgumentException) { }
        }
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            candidates.Add(Path.Combine(root, "OpenSCAD (Nightly)", "openscad.exe"));
            candidates.Add(Path.Combine(root, "OpenSCAD", "openscad.exe"));
        }
        _openscad = candidates.FirstOrDefault(File.Exists);
        return _openscad;
    }

    /// <summary>The Manifold engine (fast, exact) exists in the nightly builds and releases after 2021.01; the old release rejects the option.</summary>
    private static bool SupportsManifold(string openscad)
    {
        try
        {
            var version = FileVersionInfo.GetVersionInfo(openscad);
            if (version.FileMajorPart >= 2022) return true;
            if (version.FileMajorPart == 0 && openscad.Contains("Nightly", StringComparison.OrdinalIgnoreCase)) return true;
            return version.FileMajorPart == 0 && version.ProductVersion?.Contains("202") == true &&
                   !version.ProductVersion.Contains("2021.01");
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string program, string arguments, string folder)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(program, arguments)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        process.Start();
        process.StandardInput.Close();
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return (-1, "ERROR: the model took more than 3 minutes to build and was stopped. Lower $fn or simplify it while editing.");
        }
        return (process.ExitCode, await standardError + "\n" + await standardOutput);
    }

    /// <summary>OpenSCAD's ERROR lines (and the trace lines after them) apart from its WARNING and ECHO lines.</summary>
    private static (string Errors, string Warnings) SortMessages(string output)
    {
        var errors = new StringBuilder();
        var warnings = new StringBuilder();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (line.StartsWith("ERROR:", StringComparison.Ordinal) || line.StartsWith("TRACE:", StringComparison.Ordinal) ||
                line.StartsWith("Execution aborted", StringComparison.Ordinal))
                errors.AppendLine(line);
            else if (line.StartsWith("WARNING:", StringComparison.Ordinal) || line.StartsWith("DEPRECATED:", StringComparison.Ordinal) ||
                     line.StartsWith("ECHO:", StringComparison.Ordinal))
                warnings.AppendLine(line);
        }
        return (errors.ToString().TrimEnd(), warnings.ToString().TrimEnd());
    }

    private static string LastLines(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(12);
        return string.Join(Environment.NewLine, lines);
    }
}
