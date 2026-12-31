using System;
using System.Collections.Generic;
using System.IO;
using System.Management.Automation;
using GC;

namespace GCIE.PowerShell
{
    /// <summary>Passes the messages of the library to the PowerShell streams of a cmdlet (only valid on the pipeline thread).</summary>
    internal sealed class CmdletLog : ILog
    {
        private readonly Cmdlet cmdlet;

        public CmdletLog(Cmdlet cmdlet)
        {
            this.cmdlet = cmdlet;
        }

        // Normal information of the library (e.g. "Updating the lists ...") would only be noise in a pipeline
        public void Info(string message) { cmdlet.WriteVerbose(message); }
        public void Verbose(string message) { cmdlet.WriteVerbose(message); }
        public void Warning(string message) { cmdlet.WriteWarning(message); }

        public void Error(string message)
        {
            cmdlet.WriteError(new ErrorRecord(new InvalidOperationException(message), "GCIE.Error", ErrorCategory.NotSpecified, null));
        }
    }

    /// <summary>
    /// Base of the cmdlets that take files: -Path (with wildcards) or -LiteralPath, also from the pipeline (strings, or
    /// objects with a PSPath or FullName property, e.g. from Get-ChildItem). Paths are resolved like in PowerShell: relative
    /// to the current PowerShell location, not to the working directory of the process.
    /// </summary>
    public abstract class PathCmdlet : PSCmdlet
    {
        [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ParameterSetName = "Path")]
        [SupportsWildcards]
        [ValidateNotNullOrEmpty]
        public string[] Path { get; set; }

        [Parameter(Mandatory = true, ValueFromPipelineByPropertyName = true, ParameterSetName = "LiteralPath")]
        [Alias("PSPath", "LP", "FullName")]
        [ValidateNotNullOrEmpty]
        public string[] LiteralPath { get; set; }

        private CmdletLog log;

        internal CmdletLog Log => log ?? (log = new CmdletLog(this));

        protected override void ProcessRecord()
        {
            foreach (string file in ResolvePaths())
            {
                try
                {
                    ProcessFile(file);
                }
                catch (PipelineStoppedException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    ErrorRecord error = new ErrorRecord(e, "GCIE." + GetType().Name, ErrorCategory.ReadError, file);
                    if (e is OutOfMemoryException)
                    {
                        error.ErrorDetails = new ErrorDetails("\"" + System.IO.Path.GetFileName(file) + "\": " + Errors.GetInnerMessage(e));
                    }
                    WriteError(error);
                }
            }
        }

        /// <summary>Handles one resolved file system path.</summary>
        protected abstract void ProcessFile(string path);

        private List<string> ResolvePaths()
        {
            List<string> result = new List<string>();
            if (ParameterSetName == "LiteralPath")
            {
                foreach (string path in LiteralPath)
                {
                    string resolved = GetUnresolvedProviderPathFromPSPath(path);
                    if (File.Exists(resolved))
                    {
                        result.Add(resolved);
                    }
                    else
                    {
                        WriteError(new ErrorRecord(new FileNotFoundException("File \"" + path + "\" not found.", resolved),
                            "GCIE.FileNotFound", ErrorCategory.ObjectNotFound, path));
                    }
                }
                return result;
            }
            foreach (string path in Path)
            {
                try
                {
                    foreach (string resolved in GetResolvedProviderPathFromPSPath(path, out ProviderInfo provider))
                    {
                        if (provider.Name != "FileSystem")
                        {
                            WriteError(new ErrorRecord(new ArgumentException("\"" + path + "\" is not a path in the file system."),
                                "GCIE.NotFileSystem", ErrorCategory.InvalidArgument, path));
                            break;
                        }
                        if (Directory.Exists(resolved))
                        {
                            continue; // Wildcards can match folders, too
                        }
                        result.Add(resolved);
                    }
                }
                catch (ItemNotFoundException e)
                {
                    WriteError(new ErrorRecord(e, "GCIE.FileNotFound", ErrorCategory.ObjectNotFound, path));
                }
            }
            return result;
        }

    }

    /// <summary>What the cmdlets that extract files have in common.</summary>
    internal static class Exporting
    {
        /// <summary>Resolves the destination like PowerShell does: relative to the current location, it may not exist yet.</summary>
        public static FileExporter CreateExporter(PSCmdlet cmdlet, string destination, bool force)
        {
            string folder = cmdlet.GetUnresolvedProviderPathFromPSPath(string.IsNullOrEmpty(destination) ? "." : destination);
            return new FileExporter(folder, force, new CmdletLog(cmdlet));
        }

        /// <summary>
        /// Extracts a file if -WhatIf and -Confirm allow it. Returns null if it was not written. An error is reported, but doesn't
        /// stop the cmdlet, so the remaining files still get extracted.
        /// </summary>
        public static FileInfo Export(PSCmdlet cmdlet, FileExporter exporter, FileEntry entry, string relativePath = null)
        {
            try
            {
                string target = exporter.GetTargetPath(entry, relativePath);
                return cmdlet.ShouldProcess(entry.FullName, "Extract to \"" + System.IO.Path.Combine(exporter.Destination, target) + "\"")
                    ? exporter.Export(entry, target) : null;
            }
            catch (PipelineStoppedException)
            {
                throw;
            }
            catch (Exception e)
            {
                cmdlet.WriteError(new ErrorRecord(e, "GCIE.ExportFailed", ErrorCategory.WriteError, entry)
                {
                    // Shown instead of the message of the exception, which doesn't always name the file
                    ErrorDetails = new ErrorDetails("Could not extract \"" + entry.FullName + "\". " + Errors.GetInnerMessage(e)),
                });
                return null;
            }
        }
    }

    internal static class ImageReader
    {
        /// <summary>Reads a GameCube image or TGC file. Warns about TGC files in it that could not be read.</summary>
        public static ImageContent Read(string path, ILog log)
        {
            using (Stream stream = ImageFile.OpenRead(path))
            {
                if (!(stream is BlockStream) && ImageFile.GetFormat(stream) == ImageFormat.Unknown)
                {
                    string name = "\"" + System.IO.Path.GetFileName(path) + "\"";
                    if (RARC.IsRARC(stream))
                    {
                        throw new NotSupportedException(name + " is a RARC archive. Use Get-GCFile to list its files.");
                    }
                    throw new InvalidDataException(name + " is not supported. This command reads GameCube images.");
                }
                ImageContent content = ImageContent.Read(stream);
                content.ReportUnreadableTGCs(log);
                return content;
            }
        }

        /// <summary>The files of a GameCube image, a TGC file (see Read) or a RARC archive.</summary>
        public static FileEntry[] ReadFiles(string path, ILog log)
        {
            if (ImageFile.GetFormat(path) != ImageFormat.Unknown)
            {
                return Read(path, log).GetAllFiles();
            }
            string name = "\"" + System.IO.Path.GetFileName(path) + "\"";
            if (!IsArchive(path))
            {
                throw new InvalidDataException(name + " is not supported. This command reads GameCube images and RARC archives.");
            }
            RARC archive;
            try
            {
                archive = new RARC(path);
            }
            catch (Exception e)
            {
                throw new InvalidDataException("Could not read the archive " + name + ". " + Errors.GetInnerMessage(e), e);
            }
            string hint = archive.GetCompressedFilesMessage();
            if (hint != null)
            {
                log.Info(name + ": " + hint);
            }
            return archive.GetFiles();
        }

        private static bool IsArchive(string path)
        {
            using (FileStream stream = StreamUtil.OpenRead(path))
            {
                return RARC.IsRARC(stream);
            }
        }
    }
}
