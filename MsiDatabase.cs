using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ArenaMsi
{
    public static class Database
    {
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiOpenDatabase(string path, IntPtr mode, out uint handle);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiDatabaseImport(uint database, string folder, string file);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiDatabaseOpenView(uint database, string sql, out uint view);
        [DllImport("msi.dll")]
        private static extern uint MsiCreateRecord(uint fields);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiRecordSetString(uint record, uint field, string value);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder value, ref uint length);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiRecordSetStream(uint record, uint field, string path);
        [DllImport("msi.dll")]
        private static extern uint MsiViewExecute(uint view, uint record);
        [DllImport("msi.dll")]
        private static extern uint MsiViewFetch(uint view, out uint record);
        [DllImport("msi.dll")]
        private static extern uint MsiRecordReadStream(uint record, uint field, byte[] buffer, ref uint size);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetSummaryInformation(uint database, string databasePath, uint updateCount, out uint summary);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiSummaryInfoSetProperty(uint summary, uint property, uint type, int integerValue, IntPtr timeValue, string stringValue);
        [DllImport("msi.dll")]
        private static extern uint MsiSummaryInfoPersist(uint summary);
        [DllImport("msi.dll")]
        private static extern uint MsiDatabaseCommit(uint database);
        [DllImport("msi.dll")]
        private static extern uint MsiCloseHandle(uint handle);

        private static void Check(uint code, string action)
        {
            if (code != 0) throw new InvalidOperationException(action + " failed (MSI error " + code + ").");
        }

        private static void Set(uint summary, uint property, string value)
        {
            Check(MsiSummaryInfoSetProperty(summary, property, 30, 0, IntPtr.Zero, value), "Set summary " + property);
        }

        private static void Set(uint summary, uint property, int value, uint type = 3)
        {
            Check(MsiSummaryInfoSetProperty(summary, property, type, value, IntPtr.Zero, null), "Set summary " + property);
        }

        public static void Create(string path, string tables, string cabinet)
        {
            uint database = 0, view = 0, record = 0, summary = 0;
            try
            {
                Check(MsiOpenDatabase(path, new IntPtr(3), out database), "Create database");
                foreach (string table in Directory.GetFiles(tables, "*.idt"))
                    Check(MsiDatabaseImport(database, tables, Path.GetFileName(table)), "Import " + Path.GetFileName(table));
                Check(MsiDatabaseOpenView(database, "INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", out view), "Open streams table");
                record = MsiCreateRecord(2);
                Check(MsiRecordSetString(record, 1, Path.GetFileName(cabinet)), "Set stream name");
                Check(MsiRecordSetStream(record, 2, cabinet), "Set cabinet stream");
                Check(MsiViewExecute(view, record), "Embed cabinet");
                Check(MsiGetSummaryInformation(database, null, 20, out summary), "Open summary properties");
                Set(summary, 1, 1252, 2);
                Set(summary, 2, "Installation Database");
                Set(summary, 3, "Arena Bridge");
                Set(summary, 4, "Arena Bridge");
                Set(summary, 7, "x64;1033");
                Set(summary, 9, Guid.NewGuid().ToString("B").ToUpperInvariant());
                Set(summary, 14, 500);
                Set(summary, 15, 10);
                Set(summary, 18, "Arena Bridge Installer");
                Check(MsiSummaryInfoPersist(summary), "Save summary properties");
                Check(MsiDatabaseCommit(database), "Commit MSI");
            }
            finally
            {
                if (summary != 0) MsiCloseHandle(summary);
                if (record != 0) MsiCloseHandle(record);
                if (view != 0) MsiCloseHandle(view);
                if (database != 0) MsiCloseHandle(database);
            }
        }

        public static string ReadProductVersion(string package)
        {
            uint database = 0, view = 0, record = 0;
            try
            {
                Check(MsiOpenDatabase(package, IntPtr.Zero, out database), "Read package");
                Check(MsiDatabaseOpenView(database, "SELECT `Value` FROM `Property` WHERE `Property` = 'ProductVersion'", out view), "Find product version");
                Check(MsiViewExecute(view, 0), "Read property table");
                Check(MsiViewFetch(view, out record), "Read product version record");
                uint length = 64;
                var value = new StringBuilder((int)length);
                Check(MsiRecordGetString(record, 1, value, ref length), "Read version string");
                return value.ToString();
            }
            finally
            {
                if (record != 0) MsiCloseHandle(record);
                if (view != 0) MsiCloseHandle(view);
                if (database != 0) MsiCloseHandle(database);
            }
        }

        public static void ExtractCabinet(string package, string output)
        {
            uint database = 0, view = 0, record = 0;
            try
            {
                Check(MsiOpenDatabase(package, IntPtr.Zero, out database), "Read package");
                Check(MsiDatabaseOpenView(database, "SELECT `Data` FROM `_Streams` WHERE `Name` = 'arena-bridge.cab'", out view), "Find embedded cabinet");
                Check(MsiViewExecute(view, 0), "Open cabinet record");
                Check(MsiViewFetch(view, out record), "Read cabinet record");
                using (var stream = File.Create(output))
                {
                    var buffer = new byte[65536];
                    uint bytes;
                    do
                    {
                        bytes = (uint)buffer.Length;
                        Check(MsiRecordReadStream(record, 1, buffer, ref bytes), "Read cabinet bytes");
                        stream.Write(buffer, 0, (int)bytes);
                    } while (bytes != 0);
                }
            }
            finally
            {
                if (record != 0) MsiCloseHandle(record);
                if (view != 0) MsiCloseHandle(view);
                if (database != 0) MsiCloseHandle(database);
            }
        }
    }
}
