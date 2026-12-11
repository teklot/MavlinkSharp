using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace MavLinkSharp.Generators;

public sealed class DialectModel
{
    public string Name { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Namespace { get; set; } = "MavLinkSharp.Generated";
    public string HintName { get; set; } = "";
    public List<MessageModel> Messages { get; } = new();
    public List<EnumModel> Enums { get; } = new();

    public static DialectModel Load(DialectInput input, IReadOnlyList<DialectInput> allInputs)
    {
        var byName = allInputs.GroupBy(x => Path.GetFileName(x.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var byPath = allInputs.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dialectDocs = new List<(string path, XDocument doc)>();
        void LoadDoc(string path)
        {
            string full = path;
            DialectInput? di = null;
            if (byPath.TryGetValue(path, out var foundByPath)) { di = foundByPath; full = foundByPath.Path; }
            else
            {
                var file = Path.GetFileName(path);
                if (byName.TryGetValue(file, out var foundByName)) { di = foundByName; full = foundByName.Path; }
            }
            if (di == null) throw new FileNotFoundException($"Included dialect '{path}' was not provided as AdditionalFiles. Add it as an AdditionalFiles item.");
            if (!loaded.Add(full)) return;
            var doc = XDocument.Parse(di.Content, LoadOptions.None);
            dialectDocs.Add((full, doc));
            var root = doc.Root ?? throw new InvalidOperationException("Missing mavlink root.");
            foreach (var inc in root.Elements("include"))
            {
                var val = (inc.Value ?? "").Trim();
                if (val.Length > 0) LoadDoc(val);
            }
        }

        LoadDoc(input.Path);

        var model = new DialectModel();
        var rawBase = string.IsNullOrWhiteSpace(input.ClassName)
            ? Path.GetFileNameWithoutExtension(input.Path)
            : input.ClassName!;
        var baseName = SanitizeIdentifier(ToPascalIdentifier(rawBase));
        model.Name = Path.GetFileNameWithoutExtension(input.Path);
        model.ClassName = baseName.EndsWith("Dialect", StringComparison.Ordinal) ? baseName : baseName + "Dialect";
        model.Namespace = string.IsNullOrWhiteSpace(input.Namespace) ? "MavLinkSharp.Generated" : input.Namespace!.Trim();
        model.HintName = model.Namespace + "." + model.ClassName;

        var msgById = new Dictionary<uint, MessageModel>();
        var enumByName = new Dictionary<string, EnumModel>(StringComparer.Ordinal);

        foreach (var (_, doc) in dialectDocs)
        {
            var root = doc.Root;
            if (root == null) continue;
            foreach (var enumEl in root.Elements("enums").Elements("enum"))
            {
                var name = (string?)enumEl.Attribute("name") ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!enumByName.TryGetValue(name, out var em))
                {
                    em = new EnumModel { Name = name, Bitmask = string.Equals((string?)enumEl.Attribute("bitmask"), "true", StringComparison.OrdinalIgnoreCase) };
                    enumByName[name] = em;
                    model.Enums.Add(em);
                }
                foreach (var entryEl in enumEl.Elements("entry"))
                {
                    var entryName = (string?)entryEl.Attribute("name") ?? "";
                    var valueStr = (string?)entryEl.Attribute("value") ?? "0";
                    if (string.IsNullOrWhiteSpace(entryName)) continue;
                    if (!TryParseLong(valueStr, out var value)) continue;
                    if (em.Entries.Any(e => e.Name == entryName)) continue;
                    em.Entries.Add(new EnumEntryModel { Name = entryName, Value = value, Description = (string?)entryEl.Element("description") ?? "" });
                }
            }

            foreach (var msgEl in root.Elements("messages").Elements("message"))
            {
                var idStr = (string?)msgEl.Attribute("id");
                var name = (string?)msgEl.Attribute("name") ?? "";
                if (!uint.TryParse(idStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || string.IsNullOrWhiteSpace(name)) continue;

                var msg = new MessageModel { Id = id, Name = name, Description = (string?)msgEl.Element("description") ?? "" };
                bool inExtensions = false;
                foreach (var node in msgEl.Elements())
                {
                    if (node.Name.LocalName == "extensions") { inExtensions = true; continue; }
                    if (node.Name.LocalName != "field") continue;
                    var field = new FieldModel
                    {
                        Name = (string?)node.Attribute("name") ?? "field",
                        TypeName = (string?)node.Attribute("type") ?? "uint8_t",
                        Enum = (string?)node.Attribute("enum"),
                        Description = node.Value?.Trim() ?? "",
                        Extended = inExtensions
                    };
                    field.ComputeType();
                    msg.Fields.Add(field);
                }
                msg.ComputeLayout();
                msgById[id] = msg; // last wins, matching runtime override behavior
            }
        }

        IEnumerable<MessageModel> selected = msgById.Values.OrderBy(m => m.Id);
        if (!string.IsNullOrWhiteSpace(input.MessageIds))
        {
            var ids = new HashSet<uint>(input.MessageIds!.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => uint.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? (uint?)v : null)
                .Where(v => v.HasValue).Select(v => v!.Value));
            selected = selected.Where(m => ids.Contains(m.Id));
        }
        model.Messages.AddRange(selected);
        return model;
    }

    public static bool TryParseLong(string text, out long value)
    {
        text = text.Trim();
        bool neg = text.StartsWith("-", StringComparison.Ordinal);
        var t = neg || text.StartsWith("+", StringComparison.Ordinal) ? text.Substring(1) : text;
        ulong uv;
        bool ok;
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            ok = ulong.TryParse(t.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uv);
        else if (t.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            try { uv = Convert.ToUInt64(t.Substring(2), 2); ok = true; }
            catch { uv = 0; ok = false; }
        }
        else
            ok = ulong.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out uv);
        if (!ok) { value = 0; return false; }
        if (neg)
        {
            if (uv > (ulong)long.MaxValue + 1UL) { value = 0; return false; }
            value = unchecked(-(long)uv);
        }
        else
        {
            if (uv > long.MaxValue) value = unchecked((long)uv); // allow uint32-range values in enum storage
            else value = (long)uv;
        }
        return true;
    }

    public static string SanitizeIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "_";
        var sb = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i == 0 ? char.IsLetter(c) || c == '_' : char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
            else sb.Append('_');
        }
        if (sb.Length == 0) sb.Append('_');
        if (char.IsDigit(sb[0])) sb.Insert(0, '_');
        var s = sb.ToString();
        return Keywords.Contains(s) ? "@" + s : s;
    }

    public static string ToPascalIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "_";
        var parts = name.Split(new[] { '_', '-', ' ', '.' }, StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            if (p.Length == 0) continue;
            sb.Append(char.ToUpperInvariant(p[0]));
            for (int i = 1; i < p.Length; i++) sb.Append(char.ToLowerInvariant(p[i]));
        }
        var s = sb.Length == 0 ? SanitizeIdentifier(name) : sb.ToString();
        return SanitizeIdentifier(s);
    }

    public static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract","as","base","bool","break","byte","case","catch","char","checked","class","const","continue","decimal","default","delegate","do","double","else","enum","event","explicit","extern","false","finally","fixed","float","for","foreach","goto","if","implicit","in","int","interface","internal","is","lock","long","namespace","new","null","object","operator","out","override","params","private","protected","public","readonly","ref","return","sbyte","sealed","short","sizeof","stackalloc","static","string","struct","switch","this","throw","true","try","typeof","uint","ulong","unchecked","unsafe","ushort","using","virtual","void","volatile","while"
    };
}

public sealed class EnumModel { public string Name { get; set; } = ""; public bool Bitmask { get; set; } public List<EnumEntryModel> Entries { get; } = new(); }
public sealed class EnumEntryModel { public string Name { get; set; } = ""; public long Value { get; set; } public string Description { get; set; } = ""; }

public sealed class MessageModel
{
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<FieldModel> Fields { get; } = new();
    public List<FieldModel> OrderedFields { get; private set; } = new();
    public List<FieldModel> OrderedBaseFields { get; private set; } = new();
    public int PayloadLength { get; private set; }
    public int MaxPayloadLength { get; private set; }
    public byte CrcExtra { get; private set; }
    public string CSharpName => DialectModel.ToPascalIdentifier(Name);

    public void ComputeLayout()
    {
        foreach (var f in Fields) { f.ComputeType(); }
        OrderedFields = Fields.Where(f => !f.Extended).OrderByDescending(f => f.WireSize).ToList();
        OrderedFields.AddRange(Fields.Where(f => f.Extended));
        OrderedBaseFields = OrderedFields.Where(f => !f.Extended).ToList();
        PayloadLength = 0; MaxPayloadLength = 0;
        int offset = 0;
        foreach (var f in OrderedFields)
        {
            f.Offset = offset;
            offset += f.ByteLength;
            if (!f.Extended) PayloadLength += f.ByteLength;
            MaxPayloadLength += f.ByteLength;
        }
        CrcExtra = ComputeCrcExtra();
        AssignPropertyNames();
    }

    private void AssignPropertyNames()
    {
        var reserved = new HashSet<string>(StringComparer.Ordinal)
        {
            "MessageId","MessageName","CrcExtra","PayloadLength","MaxPayloadLength","Read","Write","TryRead","ToFrame","GetMetadata", CSharpName
        };
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in OrderedFields)
        {
            var baseName = DialectModel.SanitizeIdentifier(ToPascal(f.Name));
            if (string.IsNullOrEmpty(baseName)) baseName = "Field";
            var name = baseName;
            if (reserved.Contains(name) || !used.Add(name))
            {
                name = baseName + "Field";
                int i = 2;
                while (reserved.Contains(name) || !used.Add(name)) { name = baseName + "Field" + i; i++; }
            }
            f.PropertyName = name;
        }
    }

    private static string ToPascal(string name)
    {
        var parts = name.Split(new[] { '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            if (p.Length == 0) continue;
            sb.Append(char.ToUpperInvariant(p[0]));
            if (p.Length > 1) sb.Append(p.Substring(1).ToLowerInvariant());
        }
        var s = sb.ToString();
        return string.IsNullOrEmpty(s) ? "Field" : s;
    }

    private byte ComputeCrcExtra()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.UTF8.GetBytes(Name + " "));
        foreach (var field in OrderedBaseFields)
        {
            var type = field.TypeName;
            var bracket = type.IndexOf('[');
            if (bracket >= 0) type = type.Substring(0, bracket);
            type = type.Replace("_mavlink_version", "");
            bytes.AddRange(Encoding.UTF8.GetBytes(type + " " + field.Name + " "));
            if (field.ArrayLength > 0) bytes.Add((byte)field.ArrayLength);
        }
        ushort crc = 0xFFFF;
        foreach (var b in bytes)
        {
            var tmp = (byte)(b ^ (byte)(crc & 0xFF));
            tmp ^= (byte)(tmp << 4);
            crc = (ushort)((crc >> 8) ^ (tmp << 8) ^ (tmp << 3) ^ (tmp >> 4));
        }
        return (byte)((crc & 0xFF) ^ (crc >> 8));
    }
}

public sealed class FieldModel
{
    public string Name { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string? Enum { get; set; }
    public string Description { get; set; } = "";
    public bool Extended { get; set; }
    public int ArrayLength { get; private set; }
    public int WireSize { get; private set; }
    public int ByteLength { get; private set; }
    public int Offset { get; set; }
    public string BaseType { get; private set; } = "byte";
    public string CsType { get; private set; } = "byte";
    public string CsElementType { get; private set; } = "byte";
    public bool IsArray => ArrayLength > 0;
    public bool IsCharArray => IsArray && BaseType == "char";
    public string PropertyName { get; set; } = "";

    public void ComputeType()
    {
        var t = TypeName.Trim();
        var bracket = t.IndexOf('[');
        if (bracket >= 0)
        {
            var end = t.IndexOf(']', bracket);
            var lenStr = end > bracket ? t.Substring(bracket + 1, end - bracket - 1) : "0";
            ArrayLength = int.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 0;
            t = t.Substring(0, bracket);
        }
        BaseType = t;
        (CsElementType, WireSize) = t switch
        {
            "char" => ("byte", 1),
            "int8_t" => ("sbyte", 1),
            "uint8_t" or "uint8_t_mavlink_version" => ("byte", 1),
            "int16_t" => ("short", 2),
            "uint16_t" => ("ushort", 2),
            "int32_t" => ("int", 4),
            "uint32_t" => ("uint", 4),
            "int64_t" => ("long", 8),
            "uint64_t" => ("ulong", 8),
            "float" => ("float", 4),
            "double" => ("double", 8),
            _ => ("byte", 1)
        };
        if (BaseType == "char") CsElementType = "char";
        ByteLength = IsArray ? ArrayLength * WireSize : WireSize;
        CsType = IsArray ? CsElementType + "[]" : CsElementType;
    }

}






