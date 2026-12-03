using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Linq;
using System.Net;
using System.Collections.Specialized;
using System.Globalization;
using System.Threading;
using Ionic.Zip;
using Rampastring.Tools;
using ClientCore;

namespace DTAClient.Domain.Multiplayer.CnCNet
{
    /// <summary>
    /// Handles sharing maps.
    /// </summary>
    public static class MapSharer
    {
        public static event EventHandler<MapEventArgs> MapUploadFailed;

        public static event EventHandler<MapEventArgs> MapUploadComplete;

        public static event EventHandler<MapEventArgs> MapUploadStarted;

        public static event EventHandler<MapSharingHashEventArgs> MapDownloadFailed;

        public static event EventHandler<MapSharingHashEventArgs> MapDownloadComplete;

        public static event EventHandler<MapSharingHashEventArgs> MapDownloadStarted;

        private static readonly Queue<(string SHA1, string Game)> mapDownloadQueue = new Queue<(string SHA1, string Game)>();
        private static readonly object downloadLocker = new object();
        private static bool downloadWorkerRunning;
        private static readonly Queue<(Map Map, string Game)> mapUploadQueue = new Queue<(Map Map, string Game)>();
        private static readonly HashSet<(string SHA1, string Game)> uploadedMaps = new HashSet<(string SHA1, string Game)>();
        private static readonly object uploadLocker = new object();
        private static bool uploadWorkerRunning;

        private const string MAPDB_URL = "http://mapdb.cncnet.org/upload";
        private const int MAX_MAP_ARCHIVE_BYTES = 8 * 1024 * 1024;
        private const int MAX_EXTRACTED_MAP_BYTES = 32 * 1024 * 1024;

        /// <summary>
        /// Adds a map into the CnCNet map upload queue.
        /// </summary>
        /// <param name="map">The map.</param>
        /// <param name="myGame">The short name of the game that is being played (DTA, TI, MO, etc).</param>
        public static void UploadMap(Map map, string myGame)
        {
            var request = (Map: map, Game: myGame.ToLowerInvariant());
            lock (uploadLocker)
            {
                if (uploadedMaps.Contains((map.SHA1, request.Game)) || mapUploadQueue.Contains(request))
                    return;

                mapUploadQueue.Enqueue(request);
                if (!uploadWorkerRunning)
                {
                    new Thread(ProcessMapUploads).Start();
                    uploadWorkerRunning = true;
                }
            }
        }

        private static void ProcessMapUploads()
        {
            while (true)
            {
                (Map Map, string Game) request;
                lock (uploadLocker)
                {
                    if (mapUploadQueue.Count == 0)
                    {
                        uploadWorkerRunning = false;
                        return;
                    }

                    request = mapUploadQueue.Peek();
                }

                Map map = request.Map;
                var args = new MapEventArgs(map);
                try
                {
                    MapUploadStarted?.Invoke(null, args);
                }
                catch (Exception ex)
                {
                    Logger.Log("MapSharer: Upload start callback failed: " + ex.Message);
                }

                Logger.Log("MapSharer: Starting upload of " + map.BaseFilePath);
                bool success;
                string message;
                try
                {
                    message = MapUpload(MAPDB_URL, map, request.Game, out success);
                }
                catch (Exception ex)
                {
                    success = false;
                    message = ex.Message;
                }

                lock (uploadLocker)
                {
                    mapUploadQueue.Dequeue();
                    if (success)
                        uploadedMaps.Add((map.SHA1, request.Game));
                }

                try
                {
                    if (success)
                    {
                        Logger.Log("MapSharer: Uploaded map " + map.BaseFilePath + ".");
                        MapUploadComplete?.Invoke(null, args);
                    }
                    else
                    {
                        Logger.Log("MapSharer: Could not upload map " + map.BaseFilePath + ": " + message);
                        MapUploadFailed?.Invoke(null, args);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log("MapSharer: Upload result callback failed: " + ex.Message);
                }
            }
        }

        private static string MapUpload(string _URL, Map map, string gameName, out bool success)
        {
            ServicePointManager.Expect100Continue = false;

            string zipFile = ProgramConstants.GamePath + "Maps/Custom/" + map.SHA1 + ".zip";

            if (File.Exists(zipFile)) File.Delete(zipFile);

            string mapFileName = map.SHA1 + ".map";

            File.Copy(map.CompleteFilePath, ProgramConstants.GamePath + mapFileName);

            try
            {
                CreateZipFile(mapFileName, zipFile);
            }
            finally
            {
                try
                {
                    File.Delete(ProgramConstants.GamePath + mapFileName);
                }
                catch { }
            }

            // Upload the file to the URI. 
            // The 'UploadFile(uriString,fileName)' method implicitly uses HTTP POST method. 

            try
            {
                using (FileStream stream = File.Open(zipFile, FileMode.Open))
                {
                    List<FileToUpload> files = new List<FileToUpload>();
                    //{
                    //    new FileToUpload
                    //    {
                    //        Name = "file",
                    //        Filename = Path.GetFileName(zipFile),
                    //        ContentType = "mapZip",
                    //        Stream = stream
                    //    };
                    //};

                    FileToUpload file = new FileToUpload()
                    {
                        Name = "file",
                        Filename = Path.GetFileName(zipFile),
                        ContentType = "mapZip",
                        Stream = stream
                    };

                    files.Add(file);

                    NameValueCollection values = new NameValueCollection
                {
                    { "game", gameName.ToLower() },
                };

                    byte[] responseArray = UploadFiles(_URL, files, values);
                    string response = Encoding.UTF8.GetString(responseArray);

                    if (!response.Contains("Upload succeeded!"))
                    {
                        success = false;
                        return response;
                    }
                    Logger.Log("MapSharer: Upload response: " + response);

                    //MessageBox.Show((response));

                    success = true;
                    return String.Empty;
                }
            }
            catch (Exception ex)
            {
                success = false;
                return ex.Message;
            }
        }

        private static void CopyStream(Stream input, Stream output)
        {
            byte[] buffer = new byte[32768];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
            }
        }

        private static byte[] UploadFiles(string address, List<FileToUpload> files, NameValueCollection values)
        {
            //try
            //{
                WebRequest request = WebRequest.Create(address);
                request.Method = "POST";
                string boundary = "---------------------------" + DateTime.Now.Ticks.ToString("x", NumberFormatInfo.InvariantInfo);
                request.ContentType = "multipart/form-data; boundary=" + boundary;
                boundary = "--" + boundary;

                using (Stream requestStream = request.GetRequestStream())
                {
                    // Write the values
                    foreach (string name in values.Keys)
                    {
                        byte[] buffer = Encoding.ASCII.GetBytes(boundary + Environment.NewLine);
                        requestStream.Write(buffer, 0, buffer.Length);

                        buffer = Encoding.ASCII.GetBytes(string.Format("Content-Disposition: form-data; name=\"{0}\"{1}{1}", name, Environment.NewLine));
                        requestStream.Write(buffer, 0, buffer.Length);

                        buffer = Encoding.UTF8.GetBytes(values[name] + Environment.NewLine);
                        requestStream.Write(buffer, 0, buffer.Length);
                    }

                    // Write the files
                    foreach (FileToUpload file in files)
                    {
                        var buffer = Encoding.ASCII.GetBytes(boundary + Environment.NewLine);
                        requestStream.Write(buffer, 0, buffer.Length);

                        buffer = Encoding.UTF8.GetBytes(string.Format("Content-Disposition: form-data; name=\"{0}\"; filename=\"{1}\"{2}", file.Name, file.Filename, Environment.NewLine));
                        requestStream.Write(buffer, 0, buffer.Length);

                        buffer = Encoding.ASCII.GetBytes(string.Format("Content-Type: {0}{1}{1}", file.ContentType, Environment.NewLine));
                        requestStream.Write(buffer, 0, buffer.Length);

                        CopyStream(file.Stream, requestStream);
                        //     file.Stream.CopyTo(requestStream);
                        buffer = Encoding.ASCII.GetBytes(Environment.NewLine);
                        requestStream.Write(buffer, 0, buffer.Length);
                    }

                    byte[] boundaryBuffer = Encoding.ASCII.GetBytes(boundary + "--");
                    requestStream.Write(boundaryBuffer, 0, boundaryBuffer.Length);
                }

                using (WebResponse response = request.GetResponse())
                {
                    using (Stream responseStream = response.GetResponseStream())
                    {
                        using (MemoryStream stream = new MemoryStream())
                        {

                            CopyStream(responseStream, stream);
                            //                responseStream.CopyTo(stream);
                            return stream.ToArray();
                        }
                    }
                }
            //}
            //catch (Exception ex)
            //{
            //    Logger.Log("MapSharer: Upload request failed with message: " + ex.Message);
            //    return new byte[1];
            //}
        }

        private static void CreateZipFile(string file, string zipName)
        {
            using (ZipFile zip = new ZipFile())
            {
                zip.AddFile(file);
                zip.Save(zipName);
            }
        }

        internal static bool IsValidMapSHA1(string sha1) =>
            sha1 != null && sha1.Length == 40 && sha1.All(Uri.IsHexDigit);

        public static void DownloadMap(string sha1, string myGame)
        {
            if (!IsValidMapSHA1(sha1))
                return;

            var request = (sha1, myGame.ToLowerInvariant());
            lock (downloadLocker)
            {
                if (mapDownloadQueue.Contains(request))
                    return;

                mapDownloadQueue.Enqueue(request);
                if (!downloadWorkerRunning)
                {
                    new Thread(ProcessMapDownloads).Start();
                    downloadWorkerRunning = true;
                }
            }
        }

        private static void ProcessMapDownloads()
        {
            while (true)
            {
                (string SHA1, string Game) request;
                lock (downloadLocker)
                {
                    if (mapDownloadQueue.Count == 0)
                    {
                        downloadWorkerRunning = false;
                        return;
                    }

                    request = mapDownloadQueue.Peek();
                }

                try
                {
                    MapDownloadStarted?.Invoke(null, new MapSharingHashEventArgs(request.SHA1));
                }
                catch (Exception ex)
                {
                    Logger.Log("MapSharer: Download start callback failed: " + ex.Message);
                }

                bool success = DownloadMain(request.SHA1, request.Game, out bool mapNotFound, out string error);

                lock (downloadLocker)
                    mapDownloadQueue.Dequeue();

                try
                {
                    if (success)
                    {
                        Logger.Log("MapSharer: Downloaded map " + request.SHA1 + ".");
                        MapDownloadComplete?.Invoke(null, new MapSharingHashEventArgs(request.SHA1));
                    }
                    else
                    {
                        Logger.Log("MapSharer: Could not download map " + request.SHA1 + ": " + error);
                        MapDownloadFailed?.Invoke(null, new MapSharingHashEventArgs(request.SHA1, mapNotFound));
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log("MapSharer: Download result callback failed: " + ex.Message);
                }
            }
        }

        private static bool DownloadMain(string sha1, string myGame, out bool mapNotFound, out string error)
        {
            mapNotFound = false;
            if (!IsValidMapSHA1(sha1))
            {
                error = "Invalid map SHA1.";
                return false;
            }

            try
            {
                string url = "http://mapdb.cncnet.org/" + myGame + "/" + sha1 + ".zip";
                Logger.Log("MapSharer: Downloading URL: " + url);

                using var archive = new MemoryStream();
                using (var client = new ExtendedWebClient(10000) { Proxy = null })
                using (var response = client.OpenRead(url))
                    CopyMapData(response, archive, MAX_MAP_ARCHIVE_BYTES, "Map archive");

                archive.Position = 0;
                ExtractMap(archive, sha1, Path.Combine(ProgramConstants.GamePath, "Maps", "Custom"));
                error = null;
                return true;
            }
            catch (WebException ex)
            {
                using var response = ex.Response;
                mapNotFound = (response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound;
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void ExtractMap(Stream archive, string sha1, string directory)
        {
            string mapFileName = sha1 + MapLoader.MAP_FILE_EXTENSION;
            using var zip = ZipFile.Read(archive);
            if (zip.Count != 1)
                throw new InvalidDataException("The map archive must contain exactly one file.");

            ZipEntry entry = zip.Entries.Single();
            if (entry.IsDirectory || !string.Equals(entry.FileName, mapFileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The map archive does not contain the expected map file.");

            if (entry.UncompressedSize <= 0 || entry.UncompressedSize > MAX_EXTRACTED_MAP_BYTES)
                throw new InvalidDataException("The map has an invalid extracted size.");

            Directory.CreateDirectory(directory);
            string destination = Path.Combine(directory, mapFileName);
            string temporaryFile = Path.Combine(directory, Path.GetRandomFileName());
            bool temporaryFileCreated = false;
            try
            {
                using (var input = entry.OpenReader())
                using (var output = new FileStream(temporaryFile, FileMode.CreateNew, FileAccess.Write))
                {
                    temporaryFileCreated = true;
                    CopyMapData(input, output, MAX_EXTRACTED_MAP_BYTES, "Extracted map");
                    if (input.TotalBytesSlurped != entry.UncompressedSize || input.Crc != entry.Crc)
                        throw new InvalidDataException("The map archive is damaged.");
                }

                if (File.Exists(destination))
                    File.Replace(temporaryFile, destination, null);
                else
                    File.Move(temporaryFile, destination);

                temporaryFileCreated = false;
            }
            finally
            {
                if (temporaryFileCreated)
                {
                    try
                    {
                        File.Delete(temporaryFile);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log("MapSharer: Could not remove temporary map file: " + ex.Message);
                    }
                }
            }
        }

        private static void CopyMapData(Stream source, Stream destination, int byteLimit, string dataName)
        {
            byte[] buffer = new byte[65536];
            int remaining = byteLimit;
            int bytesRead;
            while ((bytesRead = source.Read(buffer, 0, Math.Min(buffer.Length, remaining + 1))) > 0)
            {
                if (bytesRead > remaining)
                    throw new InvalidDataException(dataName + " exceeds the size limit.");

                destination.Write(buffer, 0, bytesRead);
                remaining -= bytesRead;
            }
        }

        class FileToUpload
        {
            public FileToUpload()
            {
                ContentType = "application/octet-stream";
            }

            public string Name { get; set; }
            public string Filename { get; set; }
            public string ContentType { get; set; }
            public Stream Stream { get; set; }
        }
    }
}
