using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace IproNvrTool
{
    /// <summary>Tabel tambahan untuk tampilan ala ASM300: folder, group, sequence, map, user dan hak akses.</summary>
    public static class AsmSql
    {
        public const string Schema = @"
CREATE TABLE IF NOT EXISTS folder (
    id    INTEGER PRIMARY KEY AUTOINCREMENT,
    name  TEXT NOT NULL UNIQUE COLLATE NOCASE,
    sort  INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS folder_cam (
    folder_id INTEGER NOT NULL REFERENCES folder(id) ON DELETE CASCADE,
    nvr_id    INTEGER NOT NULL REFERENCES nvr(id) ON DELETE CASCADE,
    channel   INTEGER NOT NULL,
    PRIMARY KEY (folder_id, nvr_id, channel)
);
CREATE TABLE IF NOT EXISTS grp (
    id     INTEGER PRIMARY KEY AUTOINCREMENT,
    name   TEXT NOT NULL COLLATE NOCASE,
    layout TEXT NOT NULL DEFAULT '4',
    owner  TEXT NOT NULL DEFAULT '',
    parent_id INTEGER NOT NULL DEFAULT 0,
    sort   INTEGER NOT NULL DEFAULT 0,
    UNIQUE (name, owner)
);
CREATE TABLE IF NOT EXISTS grp_slot (
    group_id   INTEGER NOT NULL REFERENCES grp(id) ON DELETE CASCADE,
    slot_index INTEGER NOT NULL,
    nvr_id     INTEGER NOT NULL REFERENCES nvr(id) ON DELETE CASCADE,
    channel    INTEGER NOT NULL,
    PRIMARY KEY (group_id, slot_index)
);
CREATE TABLE IF NOT EXISTS seq (
    id    INTEGER PRIMARY KEY AUTOINCREMENT,
    name  TEXT NOT NULL UNIQUE COLLATE NOCASE,
    sort  INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS seq_step (
    seq_id     INTEGER NOT NULL REFERENCES seq(id) ON DELETE CASCADE,
    step_index INTEGER NOT NULL,
    group_id   INTEGER NOT NULL REFERENCES grp(id) ON DELETE CASCADE,
    seconds    INTEGER NOT NULL DEFAULT 10,
    PRIMARY KEY (seq_id, step_index)
);
CREATE TABLE IF NOT EXISTS map (
    id    INTEGER PRIMARY KEY AUTOINCREMENT,
    name  TEXT NOT NULL UNIQUE COLLATE NOCASE,
    image BLOB,
    sort  INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS map_icon (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    map_id        INTEGER NOT NULL REFERENCES map(id) ON DELETE CASCADE,
    kind          INTEGER NOT NULL DEFAULT 0,
    nvr_id        INTEGER NOT NULL DEFAULT 0,
    channel       INTEGER NOT NULL DEFAULT 0,
    target_map_id INTEGER NOT NULL DEFAULT 0,
    x             REAL NOT NULL DEFAULT 0.5,
    y             REAL NOT NULL DEFAULT 0.5
);
CREATE TABLE IF NOT EXISTS app_user (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    name      TEXT NOT NULL UNIQUE COLLATE NOCASE,
    pass_hash TEXT NOT NULL DEFAULT '',
    salt      TEXT NOT NULL DEFAULT '',
    level     INTEGER NOT NULL DEFAULT 5,
    is_admin  INTEGER NOT NULL DEFAULT 0,
    use_group INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE IF NOT EXISTS app_level (
    level INTEGER PRIMARY KEY,
    perms INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS fisheye (
    nvr_id     INTEGER NOT NULL,
    channel    INTEGER NOT NULL,
    enabled    INTEGER NOT NULL DEFAULT 1,
    mount      INTEGER NOT NULL DEFAULT 0,
    fov        REAL NOT NULL DEFAULT 180,
    cx         REAL NOT NULL DEFAULT 0.5,
    cy         REAL NOT NULL DEFAULT 0.5,
    radius     REAL NOT NULL DEFAULT 0.5,
    rot        REAL NOT NULL DEFAULT 0,
    mode       INTEGER NOT NULL DEFAULT 1,
    cam_stream INTEGER NOT NULL DEFAULT 0,
    cam_url    TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (nvr_id, channel)
);
CREATE TABLE IF NOT EXISTS bookmark (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    nvr_id    INTEGER NOT NULL,
    channel   INTEGER NOT NULL,
    utc_ticks INTEGER NOT NULL,
    name      TEXT NOT NULL DEFAULT '',
    owner     TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS ix_bookmark_cam ON bookmark (nvr_id, channel, utc_ticks);
CREATE TABLE IF NOT EXISTS view_state (
    name    TEXT PRIMARY KEY,
    layout  TEXT NOT NULL DEFAULT '',
    slots   TEXT NOT NULL DEFAULT '',
    updated TEXT NOT NULL DEFAULT ''
);
";
    }

    /// <summary>Hak akses operasi (bit) per level user.</summary>
    [Flags]
    public enum Perm
    {
        None = 0,
        Live = 1,
        Camera = 2,
        Playback = 4,
        Download = 8,
        StillPrint = 16,
        Setup = 32,
        All = 63
    }

    public class Row : Dictionary<string, object>
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        object Get(string k)
        {
            object o;
            if (!TryGetValue(k, out o) || o == null || o is DBNull) return null;
            return o;
        }

        public string S(string k) { object o = Get(k); return o == null ? "" : Convert.ToString(o, Inv); }
        public int I(string k) { object o = Get(k); return o == null ? 0 : Convert.ToInt32(o, Inv); }
        public long L(string k) { object o = Get(k); return o == null ? 0 : Convert.ToInt64(o, Inv); }
        public double D(string k) { object o = Get(k); return o == null ? 0 : Convert.ToDouble(o, Inv); }
        public byte[] B(string k) { return Get(k) as byte[]; }
    }

    public class CamRef
    {
        public long NvrId;
        public int Channel;
        public CamRef() { }
        public CamRef(long nvr, int ch) { NvrId = nvr; Channel = ch; }
        public string Key { get { return NvrId + ":" + Channel; } }
    }

    public class FolderRec
    {
        public long Id;
        public string Name = "";
        public List<CamRef> Cams = new List<CamRef>();
    }

    public class BookmarkRec
    {
        public long Id, NvrId;
        public int Channel;
        public DateTime Utc;
        public string Name = "";
    }

    public class GroupRec
    {
        public long Id;
        public string Name = "";
        public string Layout = "4";
        public string Owner = "";                       // '' = group umum; selain itu group milik user
        public long ParentId;                           // 0 = group tingkat atas; selain itu id group induk (group dalam group)
        public CamRef[] Slots = new CamRef[0];          // indeks = nomor area; null = kosong
    }

    /// <summary>Susunan pohon group (group dalam group). Induk yang hilang / tidak terlihat / berputar dianggap tingkat atas.</summary>
    public static class GroupTree
    {
        public class Node
        {
            public GroupRec G;
            public int Depth;
            public bool HasChildren;
        }

        static Dictionary<long, List<GroupRec>> ChildMap(List<GroupRec> all, out List<GroupRec> roots)
        {
            var byId = new Dictionary<long, GroupRec>();
            foreach (GroupRec g in all) byId[g.Id] = g;
            var map = new Dictionary<long, List<GroupRec>>();
            roots = new List<GroupRec>();
            foreach (GroupRec g in all)
            {
                GroupRec p;
                if (g.ParentId > 0 && g.ParentId != g.Id && byId.TryGetValue(g.ParentId, out p) && !Cycle(byId, g))
                {
                    List<GroupRec> l;
                    if (!map.TryGetValue(p.Id, out l)) map[p.Id] = l = new List<GroupRec>();
                    l.Add(g);
                }
                else roots.Add(g);
            }
            return map;
        }

        static bool Cycle(Dictionary<long, GroupRec> byId, GroupRec g)
        {
            var seen = new HashSet<long>();
            GroupRec c = g;
            while (c != null && c.ParentId > 0)
            {
                if (!seen.Add(c.Id)) return true;
                if (!byId.TryGetValue(c.ParentId, out c)) return false;
            }
            return false;
        }

        /// <summary>Urutan tampil (DFS). collapsed = id group yang ditutup (anaknya disembunyikan); null = semua terbuka.</summary>
        public static List<Node> Flatten(List<GroupRec> all, HashSet<long> collapsed)
        {
            List<GroupRec> roots;
            var map = ChildMap(all, out roots);
            var res = new List<Node>();
            foreach (GroupRec r in roots) Walk(r, 0, map, collapsed, res);
            return res;
        }

        static void Walk(GroupRec g, int d, Dictionary<long, List<GroupRec>> map, HashSet<long> collapsed, List<Node> res)
        {
            List<GroupRec> kids;
            bool has = map.TryGetValue(g.Id, out kids) && kids.Count > 0;
            res.Add(new Node { G = g, Depth = d, HasChildren = has });
            if (!has || (collapsed != null && collapsed.Contains(g.Id))) return;
            foreach (GroupRec k in kids) Walk(k, d + 1, map, collapsed, res);
        }

        /// <summary>Semua turunan (anak, cucu, ...) dari sebuah group: tidak boleh dipilih sebagai induknya.</summary>
        public static HashSet<long> Descendants(List<GroupRec> all, long id)
        {
            var res = new HashSet<long>();
            var q = new Queue<long>();
            q.Enqueue(id);
            while (q.Count > 0)
            {
                long cur = q.Dequeue();
                foreach (GroupRec g in all) if (g.ParentId == cur && g.Id != id && res.Add(g.Id)) q.Enqueue(g.Id);
            }
            return res;
        }

        public static bool HasSlots(GroupRec g)
        {
            foreach (CamRef c in g.Slots) if (c != null && c.NvrId > 0) return true;
            return false;
        }
    }

    public class SeqStep
    {
        public long GroupId;
        public string GroupName = "";
        public int Seconds = 10;
    }

    public class SeqRec
    {
        public long Id;
        public string Name = "";
        public List<SeqStep> Steps = new List<SeqStep>();
    }

    public class MapIconRec
    {
        public long Id;
        public int Kind;            // 0 kamera, 1 ikon map (pindah ke map lain)
        public long NvrId;
        public int Channel;
        public long TargetMapId;
        public double X = 0.5, Y = 0.5;
    }

    public class MapRec
    {
        public long Id;
        public string Name = "";
        public byte[] Image;
        public List<MapIconRec> Icons = new List<MapIconRec>();
    }

    public class UserRec
    {
        public long Id;
        public string Name = "";
        public int Level = 5;
        public bool IsAdmin;
        public bool UseGroup = true;
    }

    public static class AsmDb
    {
        // ---------- dasar ----------

        class Tx : IDisposable
        {
            public readonly SQLiteConnection C;
            readonly SQLiteTransaction T;
            bool done;

            public Tx()
            {
                Db.Init();
                C = Db.Open();
                T = C.BeginTransaction();
            }

            public long Exec(string sql, params object[] kv)
            {
                using (var cmd = new SQLiteCommand(sql, C, T))
                {
                    for (int i = 0; i + 1 < kv.Length; i += 2) Db.P(cmd, (string)kv[i], kv[i + 1]);
                    cmd.ExecuteNonQuery();
                }
                return C.LastInsertRowId;
            }

            public void Commit()
            {
                T.Commit();
                done = true;
            }

            public void Dispose()
            {
                // transaksi yang belum di-commit dibatalkan (rollback) sebelum koneksi kembali ke pool
                try { if (T != null) T.Dispose(); } catch { }
                C.Dispose();
            }
        }

        static List<Row> Rows(string sql, params object[] kv)
        {
            Db.Init();
            var list = new List<Row>();
            using (SQLiteConnection c = Db.Open())
            using (var cmd = new SQLiteCommand(sql, c))
            {
                for (int i = 0; i + 1 < kv.Length; i += 2) Db.P(cmd, (string)kv[i], kv[i + 1]);
                using (SQLiteDataReader r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var row = new Row();
                        for (int i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.GetValue(i);
                        list.Add(row);
                    }
                }
            }
            return list;
        }

        static long Exec(string sql, params object[] kv)
        {
            using (var t = new Tx())
            {
                long id = t.Exec(sql, kv);
                t.Commit();
                return id;
            }
        }

        static void Reorder(string table, List<long> ids)
        {
            using (var t = new Tx())
            {
                for (int i = 0; i < ids.Count; i++) t.Exec("UPDATE " + table + " SET sort = @s WHERE id = @id", "@s", i, "@id", ids[i]);
                t.Commit();
            }
        }

        // ---------- status tampilan terakhir (dipulihkan saat aplikasi / PC restart) ----------

        public static void SaveViewState(string name, string layout, CamRef[] slots)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; slots != null && i < slots.Length; i++)
            {
                if (i > 0) sb.Append(',');
                if (slots[i] != null) sb.Append(slots[i].NvrId).Append(':').Append(slots[i].Channel);
            }
            Exec("INSERT OR REPLACE INTO view_state (name, layout, slots, updated) VALUES (@n, @l, @s, @u)",
                "@n", name, "@l", layout ?? "", "@s", sb.ToString(), "@u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }

        /// <summary>Status tampilan terakhir; null bila belum pernah disimpan.</summary>
        public static string LoadViewState(string name, out CamRef[] slots)
        {
            slots = null;
            List<Row> rows = Rows("SELECT layout, slots FROM view_state WHERE name = @n", "@n", name);
            if (rows.Count == 0) return null;
            string[] parts = Convert.ToString(rows[0]["slots"]).Split(',');
            slots = new CamRef[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string[] p = parts[i].Split(':');
                long n; int c;
                if (p.Length == 2 && long.TryParse(p[0], out n) && int.TryParse(p[1], out c)) slots[i] = new CamRef(n, c);
            }
            string lay = Convert.ToString(rows[0]["layout"]);
            return lay.Length == 0 ? null : lay;
        }

        // ---------- fisheye ----------

        public static List<FisheyeRec> ListFisheye()
        {
            var list = new List<FisheyeRec>();
            foreach (Row r in Rows("SELECT * FROM fisheye"))
            {
                var f = new FisheyeRec();
                f.NvrId = r.L("nvr_id"); f.Channel = r.I("channel"); f.Enabled = r.I("enabled") == 1;
                f.Mount = r.I("mount"); f.Fov = r.D("fov"); f.Cx = r.D("cx"); f.Cy = r.D("cy");
                f.Radius = r.D("radius"); f.Rot = r.D("rot"); f.Mode = r.I("mode");
                f.CamStream = r.I("cam_stream") == 1; f.CamUrl = r.S("cam_url");
                list.Add(f);
            }
            return list;
        }

        public static void SaveFisheye(FisheyeRec f)
        {
            Exec("INSERT OR REPLACE INTO fisheye (nvr_id, channel, enabled, mount, fov, cx, cy, radius, rot, mode, cam_stream, cam_url) " +
                 "VALUES (@n, @c, @e, @m, @f, @cx, @cy, @r, @rot, @mode, @cs, @cu)",
                "@n", f.NvrId, "@c", f.Channel, "@e", f.Enabled ? 1 : 0, "@m", f.Mount, "@f", f.Fov, "@cx", f.Cx, "@cy", f.Cy,
                "@r", f.Radius, "@rot", f.Rot, "@mode", f.Mode, "@cs", f.CamStream ? 1 : 0, "@cu", f.CamUrl ?? "");
        }

        public static void DeleteFisheye(long nvrId, int channel)
        {
            Exec("DELETE FROM fisheye WHERE nvr_id = @n AND channel = @c", "@n", nvrId, "@c", channel);
        }

        // ---------- folder ----------

        public static List<FolderRec> ListFolders()
        {
            var list = new List<FolderRec>();
            foreach (Row r in Rows("SELECT * FROM folder ORDER BY sort, id"))
            {
                var f = new FolderRec();
                f.Id = r.L("id");
                f.Name = r.S("name");
                foreach (Row c in Rows("SELECT * FROM folder_cam WHERE folder_id = @id ORDER BY nvr_id, channel", "@id", f.Id))
                    f.Cams.Add(new CamRef(c.L("nvr_id"), c.I("channel")));
                list.Add(f);
            }
            return list;
        }

        public static long SaveFolder(FolderRec f)
        {
            using (var t = new Tx())
            {
                if (f.Id == 0)
                    f.Id = t.Exec("INSERT INTO folder (name, sort) VALUES (@n, (SELECT IFNULL(MAX(sort),0)+1 FROM folder))", "@n", f.Name);
                else
                    t.Exec("UPDATE folder SET name = @n WHERE id = @id", "@n", f.Name, "@id", f.Id);
                t.Exec("DELETE FROM folder_cam WHERE folder_id = @id", "@id", f.Id);
                foreach (CamRef c in f.Cams)
                    t.Exec("INSERT OR IGNORE INTO folder_cam (folder_id, nvr_id, channel) VALUES (@f, @n, @c)", "@f", f.Id, "@n", c.NvrId, "@c", c.Channel);
                t.Commit();
            }
            Db.RaiseChanged();
            return f.Id;
        }

        public static void DeleteFolder(long id)
        {
            Exec("DELETE FROM folder WHERE id = @id", "@id", id);
            Db.RaiseChanged();
        }

        public static void ReorderFolders(List<long> ids)
        {
            Reorder("folder", ids);
            Db.RaiseChanged();
        }

        // ---------- group ----------

        public static List<GroupRec> ListGroups()
        {
            var list = new List<GroupRec>();
            foreach (Row r in Rows("SELECT * FROM grp ORDER BY sort, id")) list.Add(LoadGroup(r));
            return list;
        }

        static GroupRec LoadGroup(Row r)
        {
            var g = new GroupRec();
            g.Id = r.L("id");
            g.Name = r.S("name");
            g.Layout = r.S("layout");
            g.Owner = r.S("owner");
            g.ParentId = r.L("parent_id");
            int max = -1;
            List<Row> slots = Rows("SELECT * FROM grp_slot WHERE group_id = @id ORDER BY slot_index", "@id", g.Id);
            foreach (Row s in slots) max = Math.Max(max, s.I("slot_index"));
            g.Slots = new CamRef[max + 1];
            foreach (Row s in slots) g.Slots[s.I("slot_index")] = new CamRef(s.L("nvr_id"), s.I("channel"));
            return g;
        }

        public static GroupRec GetGroup(long id)
        {
            List<Row> rows = Rows("SELECT * FROM grp WHERE id = @id", "@id", id);
            return rows.Count == 0 ? null : LoadGroup(rows[0]);
        }

        // ---------- bookmark (disimpan lokal di database aplikasi; tidak ikut sinkron server) ----------

        public static List<BookmarkRec> ListBookmarks(long nvrId, int channel)
        {
            var list = new List<BookmarkRec>();
            foreach (Row r in Rows("SELECT * FROM bookmark WHERE nvr_id = @n AND channel = @c ORDER BY utc_ticks", "@n", nvrId, "@c", channel))
                list.Add(new BookmarkRec { Id = r.L("id"), NvrId = r.L("nvr_id"), Channel = r.I("channel"), Utc = new DateTime(r.L("utc_ticks"), DateTimeKind.Utc), Name = r.S("name") });
            return list;
        }

        public static long AddBookmark(long nvrId, int channel, DateTime utc, string name)
        {
            return Exec("INSERT INTO bookmark (nvr_id, channel, utc_ticks, name, owner) VALUES (@n, @c, @t, @m, @o)",
                "@n", nvrId, "@c", channel, "@t", utc.ToUniversalTime().Ticks, "@m", name ?? "", "@o", AsmApp.UserKey);
        }

        public static void RenameBookmark(long id, string name) { Exec("UPDATE bookmark SET name = @m WHERE id = @id", "@m", name ?? "", "@id", id); }

        public static void DeleteBookmark(long id) { Exec("DELETE FROM bookmark WHERE id = @id", "@id", id); }

        public static long SaveGroup(GroupRec g)
        {
            if (ServerLink.Enabled) return ServerLink.SaveGroup(g);
            using (var t = new Tx())
            {
                if (g.Id == 0)
                    g.Id = t.Exec("INSERT INTO grp (name, layout, owner, parent_id, sort) VALUES (@n, @l, @o, @p, (SELECT IFNULL(MAX(sort),0)+1 FROM grp))",
                        "@n", g.Name, "@l", g.Layout, "@o", g.Owner ?? "", "@p", g.ParentId);
                else
                    t.Exec("UPDATE grp SET name = @n, layout = @l, parent_id = @p WHERE id = @id", "@n", g.Name, "@l", g.Layout, "@p", g.ParentId, "@id", g.Id);
                t.Exec("DELETE FROM grp_slot WHERE group_id = @id", "@id", g.Id);
                for (int i = 0; i < g.Slots.Length; i++)
                {
                    CamRef c = g.Slots[i];
                    if (c == null || c.NvrId <= 0 || c.Channel <= 0) continue;
                    t.Exec("INSERT INTO grp_slot (group_id, slot_index, nvr_id, channel) VALUES (@g, @i, @n, @c)",
                        "@g", g.Id, "@i", i, "@n", c.NvrId, "@c", c.Channel);
                }
                t.Commit();
            }
            return g.Id;
        }

        public static void DeleteGroup(long id)
        {
            if (ServerLink.Enabled) { ServerLink.DeleteGroup(id); return; }
            Exec("UPDATE grp SET parent_id = 0 WHERE parent_id = @id", "@id", id);   // anak group naik ke tingkat atas
            Exec("DELETE FROM grp WHERE id = @id", "@id", id);
        }

        public static void ReorderGroups(List<long> ids)
        {
            if (ServerLink.Enabled) { ServerLink.Reorder("groups", ids); return; }
            Reorder("grp", ids);
        }

        // ---------- sequence ----------

        public static List<SeqRec> ListSequences()
        {
            var list = new List<SeqRec>();
            foreach (Row r in Rows("SELECT * FROM seq ORDER BY sort, id"))
            {
                var s = new SeqRec();
                s.Id = r.L("id");
                s.Name = r.S("name");
                foreach (Row st in Rows("SELECT s.*, g.name AS gname FROM seq_step s JOIN grp g ON g.id = s.group_id WHERE s.seq_id = @id ORDER BY s.step_index", "@id", s.Id))
                {
                    var x = new SeqStep();
                    x.GroupId = st.L("group_id");
                    x.GroupName = st.S("gname");
                    x.Seconds = Math.Max(1, st.I("seconds"));
                    s.Steps.Add(x);
                }
                list.Add(s);
            }
            return list;
        }

        public static long SaveSequence(SeqRec s)
        {
            if (ServerLink.Enabled) return ServerLink.SaveSequence(s);
            using (var t = new Tx())
            {
                if (s.Id == 0)
                    s.Id = t.Exec("INSERT INTO seq (name, sort) VALUES (@n, (SELECT IFNULL(MAX(sort),0)+1 FROM seq))", "@n", s.Name);
                else
                    t.Exec("UPDATE seq SET name = @n WHERE id = @id", "@n", s.Name, "@id", s.Id);
                t.Exec("DELETE FROM seq_step WHERE seq_id = @id", "@id", s.Id);
                for (int i = 0; i < s.Steps.Count; i++)
                    t.Exec("INSERT INTO seq_step (seq_id, step_index, group_id, seconds) VALUES (@s, @i, @g, @sec)",
                        "@s", s.Id, "@i", i, "@g", s.Steps[i].GroupId, "@sec", s.Steps[i].Seconds);
                t.Commit();
            }
            return s.Id;
        }

        public static void DeleteSequence(long id)
        {
            if (ServerLink.Enabled) { ServerLink.DeleteSequence(id); return; }
            Exec("DELETE FROM seq WHERE id = @id", "@id", id);
        }

        public static void ReorderSequences(List<long> ids)
        {
            if (ServerLink.Enabled) { ServerLink.Reorder("sequences", ids); return; }
            Reorder("seq", ids);
        }

        // ---------- map ----------

        public static List<MapRec> ListMaps(bool withImage)
        {
            var list = new List<MapRec>();
            string sql = withImage ? "SELECT * FROM map ORDER BY sort, id" : "SELECT id, name, sort FROM map ORDER BY sort, id";
            foreach (Row r in Rows(sql))
            {
                var m = new MapRec();
                m.Id = r.L("id");
                m.Name = r.S("name");
                if (withImage) m.Image = r.B("image");
                foreach (Row i in Rows("SELECT * FROM map_icon WHERE map_id = @id ORDER BY id", "@id", m.Id))
                    m.Icons.Add(LoadIcon(i));
                list.Add(m);
            }
            return list;
        }

        static MapIconRec LoadIcon(Row i)
        {
            var x = new MapIconRec();
            x.Id = i.L("id");
            x.Kind = i.I("kind");
            x.NvrId = i.L("nvr_id");
            x.Channel = i.I("channel");
            x.TargetMapId = i.L("target_map_id");
            x.X = i.D("x");
            x.Y = i.D("y");
            return x;
        }

        public static MapRec GetMap(long id)
        {
            List<Row> rows = Rows("SELECT * FROM map WHERE id = @id", "@id", id);
            if (rows.Count == 0) return null;
            var m = new MapRec();
            m.Id = id;
            m.Name = rows[0].S("name");
            m.Image = rows[0].B("image");
            foreach (Row i in Rows("SELECT * FROM map_icon WHERE map_id = @id ORDER BY id", "@id", id)) m.Icons.Add(LoadIcon(i));
            return m;
        }

        /// <summary>Simpan map beserta semua ikonnya (ikon lama diganti).</summary>
        public static long SaveMap(MapRec m)
        {
            using (var t = new Tx())
            {
                if (m.Id == 0)
                    m.Id = t.Exec("INSERT INTO map (name, image, sort) VALUES (@n, @img, (SELECT IFNULL(MAX(sort),0)+1 FROM map))", "@n", m.Name, "@img", m.Image);
                else
                    t.Exec("UPDATE map SET name = @n, image = @img WHERE id = @id", "@n", m.Name, "@img", m.Image, "@id", m.Id);
                t.Exec("DELETE FROM map_icon WHERE map_id = @id", "@id", m.Id);
                foreach (MapIconRec i in m.Icons)
                    t.Exec("INSERT INTO map_icon (map_id, kind, nvr_id, channel, target_map_id, x, y) VALUES (@m, @k, @n, @c, @t, @x, @y)",
                        "@m", m.Id, "@k", i.Kind, "@n", i.NvrId, "@c", i.Channel, "@t", i.TargetMapId, "@x", i.X, "@y", i.Y);
                t.Commit();
            }
            return m.Id;
        }

        public static void DeleteMap(long id)
        {
            Exec("DELETE FROM map WHERE id = @id", "@id", id);
            Exec("DELETE FROM map_icon WHERE kind = 1 AND target_map_id = @id", "@id", id);
        }

        public static void ReorderMaps(List<long> ids)
        {
            Reorder("map", ids);
        }

        // ---------- user ----------

        static string Hash(string pass, string saltB64)
        {
            byte[] salt = Convert.FromBase64String(saltB64);
            using (var kdf = new Rfc2898DeriveBytes(pass ?? "", salt, 10000))
                return Convert.ToBase64String(kdf.GetBytes(32));
        }

        static string NewSalt()
        {
            var b = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return Convert.ToBase64String(b);
        }

        static UserRec LoadUser(Row r)
        {
            var u = new UserRec();
            u.Id = r.L("id");
            u.Name = r.S("name");
            u.Level = r.I("level");
            u.IsAdmin = r.I("is_admin") == 1;
            u.UseGroup = r.I("use_group") == 1;
            return u;
        }

        public static List<UserRec> ListUsers()
        {
            if (ServerLink.Enabled) { List<UserRec> su = ServerLink.ListUsers(); if (su != null) return su; }
            var list = new List<UserRec>();
            foreach (Row r in Rows("SELECT * FROM app_user ORDER BY is_admin DESC, name")) list.Add(LoadUser(r));
            return list;
        }

        public static bool HasAdmin()
        {
            if (ServerLink.Enabled) return true;   // akun dikelola di server
            return Rows("SELECT id FROM app_user WHERE is_admin = 1").Count > 0;
        }

        /// <summary>Simpan user. pass null = password tidak diubah (untuk user yang sudah ada).</summary>
        public static void SaveUser(UserRec u, string pass)
        {
            if (ServerLink.Enabled) { ServerLink.SaveUser(u, pass); return; }
            using (var t = new Tx())
            {
                if (u.Id == 0)
                {
                    string salt = NewSalt();
                    u.Id = t.Exec("INSERT INTO app_user (name, pass_hash, salt, level, is_admin, use_group) VALUES (@n, @h, @s, @l, @a, @g)",
                        "@n", u.Name, "@h", Hash(pass, salt), "@s", salt, "@l", u.Level, "@a", u.IsAdmin ? 1 : 0, "@g", u.UseGroup ? 1 : 0);
                }
                else
                {
                    t.Exec("UPDATE app_user SET name = @n, level = @l, use_group = @g WHERE id = @id",
                        "@n", u.Name, "@l", u.Level, "@g", u.UseGroup ? 1 : 0, "@id", u.Id);
                    if (pass != null)
                    {
                        string salt = NewSalt();
                        t.Exec("UPDATE app_user SET pass_hash = @h, salt = @s WHERE id = @id", "@h", Hash(pass, salt), "@s", salt, "@id", u.Id);
                    }
                }
                t.Commit();
            }
        }

        public static void DeleteUser(long id)
        {
            if (ServerLink.Enabled) { ServerLink.DeleteUser(id); return; }
            Exec("DELETE FROM app_user WHERE id = @id AND is_admin = 0", "@id", id);
        }

        /// <summary>User bila nama+password benar, selain itu null.</summary>
        public static UserRec Login(string name, string pass)
        {
            if (ServerLink.Enabled)
            {
                string err; bool unreachable;
                UserRec su = ServerLink.Login(name, pass, out err, out unreachable);
                if (su != null) { try { CacheUser(su, pass); } catch (Exception ex) { Log.Write("Save user cache: " + ex.Message); } return su; }
                if (!unreachable) return null;      // server menolak (nama/password salah)
                // server mati: boleh masuk dengan akun yang pernah login di PC ini
            }
            List<Row> rows = Rows("SELECT * FROM app_user WHERE name = @n", "@n", name ?? "");
            if (rows.Count == 0) return null;
            Row r = rows[0];
            string salt = r.S("salt");
            if (salt.Length == 0) return null;
            return Hash(pass, salt) == r.S("pass_hash") ? LoadUser(r) : null;
        }

        /// <summary>Simpan akun yang berhasil login ke server sebagai cache lokal (untuk login saat server tidak terjangkau).</summary>
        static void CacheUser(UserRec u, string pass)
        {
            string salt = NewSalt();
            using (var t = new Tx())
            {
                t.Exec("DELETE FROM app_user WHERE name = @n OR id = @id", "@n", u.Name, "@id", u.Id);
                t.Exec("INSERT INTO app_user (id, name, pass_hash, salt, level, is_admin, use_group) VALUES (@id, @n, @h, @s, @l, @a, @g)",
                    "@id", u.Id, "@n", u.Name, "@h", Hash(pass, salt), "@s", salt, "@l", u.Level, "@a", u.IsAdmin ? 1 : 0, "@g", u.UseGroup ? 1 : 0);
                t.Commit();
            }
        }

        /// <summary>Syarat password: 8-32 karakter, memuat minimal 3 dari 4 jenis (huruf besar, kecil, angka, simbol).</summary>
        public static string CheckPassword(string p)
        {
            if (p == null || p.Length < 8 || p.Length > 32) return "The password must be 8-32 characters.";
            int kinds = 0;
            bool up = false, lo = false, dg = false, sy = false;
            foreach (char ch in p)
            {
                if (char.IsUpper(ch)) up = true;
                else if (char.IsLower(ch)) lo = true;
                else if (char.IsDigit(ch)) dg = true;
                else sy = true;
            }
            if (up) kinds++;
            if (lo) kinds++;
            if (dg) kinds++;
            if (sy) kinds++;
            return kinds >= 3 ? null : "The password must contain at least 3 of 4 types: uppercase letters, lowercase letters, digits, symbols.";
        }

        // ---------- level ----------

        static Perm DefaultPerm(int level)
        {
            switch (level)
            {
                case 0: return Perm.All;
                case 1: return Perm.Live | Perm.Camera | Perm.Playback | Perm.Download | Perm.StillPrint;
                case 2: return Perm.Live | Perm.Camera | Perm.Playback | Perm.StillPrint;
                case 3: return Perm.Live | Perm.Camera | Perm.StillPrint;
                case 4: return Perm.Live | Perm.Camera;
                default: return Perm.Live;
            }
        }

        public static Perm GetPerm(int level)
        {
            foreach (Row r in Rows("SELECT perms FROM app_level WHERE level = @l", "@l", level)) return (Perm)r.I("perms");
            return DefaultPerm(level);
        }

        public static void SetPerm(int level, Perm p)
        {
            Exec("INSERT OR REPLACE INTO app_level (level, perms) VALUES (@l, @p)", "@l", level, "@p", (int)p);
        }
    }
}
