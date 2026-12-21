using FileDB.Model.FileFormats;
using System.IO.Abstractions;
using System.Text;

namespace FileDB.Export.SearchResult;

public interface IM3uExporter
{
    void Export(M3uExportData data, string filename);
}

public class M3uExporter(IFileSystem fileSystem) : IM3uExporter
{
    public void Export(M3uExportData data, string filename)
    {
        var m3uLinebreak = "\r\n";
        int duration = 10; // Note: VLC ignore the duration information when showing images in a playlist
        var content = new StringBuilder();
        content.Append("#EXTM3U").Append(m3uLinebreak);
        content.Append("#PLAYLIST:").Append(data.Name).Append(m3uLinebreak);
        foreach (var file in data.Files)
        {
            content.Append("#EXTINF:").Append(duration).Append(',').Append(file.OriginalPath).Append(m3uLinebreak);
            content.Append(file.ExportedPath).Append(m3uLinebreak);
        }

        fileSystem.File.WriteAllText(filename, content.ToString());
    }
}
