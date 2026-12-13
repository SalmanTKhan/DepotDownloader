// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using ProtoBuf;

namespace DepotDownloader
{
    [ProtoContract]
    public class DepotConfigStore
    {
        [ProtoMember(1)]
        public Dictionary<uint, ulong> InstalledManifestIDs { get; private set; }

        string FileName;

        DepotConfigStore()
        {
            InstalledManifestIDs = [];
        }

        public static DepotConfigStore LoadFromFile(string filename)
        {
            DepotConfigStore store;
            if (File.Exists(filename))
            {
                using var fs = File.Open(filename, FileMode.Open);
                using var ds = new DeflateStream(fs, CompressionMode.Decompress);
                store = ProtobufModel.Instance.Deserialize<DepotConfigStore>(ds);
            }
            else
            {
                store = new DepotConfigStore();
            }

            store.FileName = filename;
            return store;
        }

        public void Save()
        {
            var temporary = FileName + ".tmp";
            using (var fs = File.Open(temporary, FileMode.Create))
            using (var ds = new DeflateStream(fs, CompressionMode.Compress))
            {
                ProtobufModel.Instance.Serialize(ds, this);
            }
            File.Move(temporary, FileName, true);
        }
    }
}
