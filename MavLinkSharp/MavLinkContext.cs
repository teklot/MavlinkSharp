using MavLinkSharp.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace MavLinkSharp
{
    /// <summary>
    /// Represents a MAVLink dialect context, holding message and enum metadata.
    /// Use multiple contexts to handle different dialects simultaneously.
    /// </summary>
    public class MavLinkContext
    {
        private readonly Dictionary<string, MavLink> _dialects = new Dictionary<string, MavLink>();
        private readonly object _initLock = new object();

        /// <summary>
        /// The message and enum metadata for this context.
        /// </summary>
        public Metadata Metadata { get; } = new Metadata();

        /// <summary>
        /// Indicates whether this context has been initialized.
        /// </summary>
        public bool IsInitialized { get; private set; }

        /// <summary>
        /// The global default context for backward compatibility.
        /// </summary>
        public static MavLinkContext Default { get; } = new MavLinkContext();

        /// <summary>
        /// Throws an exception if the context has not been initialized.
        /// </summary>
        public void ThrowIfNotInitialized()
        {
            if (!IsInitialized)
            {
                throw new InvalidOperationException("MavLink context must be initialized before use.");
            }
        }

        /// <summary>
        /// Initializes the context using the given dialect type.
        /// </summary>
        /// <param name="dialectType">The type of the dialect to initialize.</param>
        /// <param name="messageIds">Optional. A list of message IDs to include for parsing. If empty, all messages from the dialect are included.</param>
        public void Initialize(DialectType dialectType, params uint[] messageIds)
        {
            string dialectPath = dialectType switch
            {
                DialectType.All => "all.xml",
                DialectType.Ardupilotmega => "ardupilotmega.xml",
                DialectType.ASLUAV => "ASLUAV.xml",
                DialectType.AVSSUAS => "AVSSUAS.xml",
                DialectType.Common => "common.xml",
                DialectType.Cubepilot => "cubepilot.xml",
                DialectType.Development => "development.xml",
                DialectType.Icarous => "icarous.xml",
                DialectType.Matrixpilot => "matrixpilot.xml",
                DialectType.Minimal => "minimal.xml",
                DialectType.Paparazzi => "paparazzi.xml",
                DialectType.PythonArrayTest => "python_array_test.xml",
                DialectType.Standard => "standard.xml",
                DialectType.Storm32 => "storm32.xml",
                DialectType.Test => "test.xml",
                DialectType.Ualberta => "ualberta.xml",
                DialectType.UAvionix => "uAvionix.xml",
                _ => throw new ArgumentOutOfRangeException(nameof(dialectType), dialectType, null),
            };

            Initialize(dialectPath, messageIds);
        }

        /// <summary>
        /// Initializes the context using the given dialect path.
        /// </summary>
        /// <param name="dialectPath">The path to the main dialect file.</param>
        /// <param name="messageIds">Optional. A list of message IDs to include for parsing. If empty, all messages from the dialect are included.</param>
        public void Initialize(string dialectPath = "common.xml", params uint[] messageIds)
        {
            lock (_initLock)
            {
                if (IsInitialized) return;

                var dialects = Deserialize(dialectPath);
                Metadata.Initialize(dialects);
                IncludeMessages(messageIds);
                IsInitialized = true;
            }
        }

        /// <summary>
        /// Initializes the context using a compile-time generated dialect.
        /// </summary>
        /// <param name="dialect">The generated dialect.</param>
        /// <param name="messageIds">Optional. A list of message IDs to include for parsing. If empty, all messages from the dialect are included.</param>
        public void Initialize(IMavLinkGeneratedDialect dialect, params uint[] messageIds)
        {
            if (dialect == null) throw new ArgumentNullException(nameof(dialect));

            lock (_initLock)
            {
                if (IsInitialized) return;

                dialect.Register(this);
                IncludeMessages(messageIds);
                IsInitialized = true;
            }
        }

        /// <summary>
        /// Registers a compile-time generated dialect into this context.
        /// </summary>
        /// <param name="dialect">The generated dialect.</param>
        /// <param name="messageIds">Optional. A list of message IDs to include for parsing. If empty, all messages from the dialect are included.</param>
        public void Register(IMavLinkGeneratedDialect dialect, params uint[] messageIds)
        {
            if (dialect == null) throw new ArgumentNullException(nameof(dialect));

            lock (_initLock)
            {
                dialect.Register(this);
                IncludeMessages(messageIds);
                IsInitialized = true;
            }
        }

        private Dictionary<string, MavLink> Deserialize(string dialectPath)
        {
            var resolved = ResolveDialectPath(dialectPath);
            var dialectFileName = Path.GetFileName(resolved);

            if (!_dialects.ContainsKey(dialectFileName))
            {
                var dialect = LoadDialect(resolved);

                foreach (var include in dialect.Includes)
                {
                    Deserialize(include);
                }

                _dialects[dialectFileName] = dialect;
            }

            return _dialects;
        }

        private static string ResolveDialectPath(string dialectPath)
        {
            if (File.Exists(dialectPath)) return dialectPath;

            var altPath = Path.Combine("Dialects", dialectPath);
            if (File.Exists(altPath)) return altPath;

            altPath = Path.Combine(AppContext.BaseDirectory, "Dialects", dialectPath);
            if (File.Exists(altPath)) return altPath;

            throw new FileNotFoundException($"{dialectPath} not found (searched locally and in {altPath}).");
        }

        private static MavLink LoadDialect(string path)
        {
            var doc = XDocument.Load(path, LoadOptions.None);
            var root = doc.Root ?? throw new InvalidOperationException("Missing mavlink root element.");
            var dialect = new MavLink
            {
                Version = (string?)root.Element("version"),
                Dialect = (string?)root.Element("dialect"),
            };

            foreach (var include in root.Elements("include"))
            {
                var value = (include.Value ?? string.Empty).Trim();
                if (value.Length > 0) dialect.Includes.Add(value);
            }

            foreach (var enumEl in root.Elements("enums").Elements("enum"))
            {
                dialect.Enums.Add(ReadEnum(enumEl));
            }

            foreach (var msgEl in root.Elements("messages").Elements("message"))
            {
                dialect.Messages.Add(ReadMessage(msgEl));
            }

            return dialect;
        }

        private static Enum ReadEnum(XElement enumEl)
        {
            var e = new Enum
            {
                Name = (string?)enumEl.Attribute("name") ?? string.Empty,
                Description = ((string?)enumEl.Element("description") ?? string.Empty).Trim(),
                Bitmask = string.Equals((string?)enumEl.Attribute("bitmask"), "true", StringComparison.OrdinalIgnoreCase),
            };

            foreach (var entryEl in enumEl.Elements("entry"))
            {
                e.Entries.Add(ReadEntry(entryEl));
            }

            return e;
        }

        private static Entry ReadEntry(XElement entryEl)
        {
            var entry = new Entry
            {
                Name = (string?)entryEl.Attribute("name") ?? string.Empty,
                Description = ((string?)entryEl.Element("description") ?? string.Empty).Trim(),
            };

            var valStr = (string?)entryEl.Attribute("value");
            if (TryParseLongFlexible(valStr, out var val)) entry.Value = val;
            return entry;
        }

        private static Message ReadMessage(XElement msgEl)
        {
            var msg = new Message
            {
                Name = (string?)msgEl.Attribute("name") ?? string.Empty,
                Description = ((string?)msgEl.Element("description") ?? string.Empty).Trim(),
            };

            var idStr = (string?)msgEl.Attribute("id");
            if (uint.TryParse(idStr, out var id)) msg.Id = id;

            bool inExtensions = false;
            foreach (var node in msgEl.Elements())
            {
                if (node.Name.LocalName == "extensions")
                {
                    inExtensions = true;
                    continue;
                }

                if (node.Name.LocalName != "field") continue;
                msg.Fields.Add(ReadField(node, inExtensions));
            }

            return msg;
        }

        private static Field ReadField(XElement fieldEl, bool extended)
        {
            var field = new Field
            {
                Name = (string?)fieldEl.Attribute("name") ?? string.Empty,
                Type = (string?)fieldEl.Attribute("type") ?? string.Empty,
                Enum = (string?)fieldEl.Attribute("enum"),
                Units = (string?)fieldEl.Attribute("units"),
                Display = (string?)fieldEl.Attribute("display"),
                PrintFormat = (string?)fieldEl.Attribute("print_format"),
                Default = (string?)fieldEl.Attribute("default"),
                Invalid = (string?)fieldEl.Attribute("invalid"),
                TagBody = (fieldEl.Value ?? string.Empty).Trim(),
                Extended = extended,
            };

            var instance = (string?)fieldEl.Attribute("instance");
            if (bool.TryParse(instance, out var isInstance)) field.Instance = isInstance;
            return field;
        }

        private static bool TryParseLongFlexible(string? s, out long value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s!.Trim();
            bool negative = s.StartsWith("-", StringComparison.Ordinal);
            var t = negative ? s.Substring(1) : s;
            var style = System.Globalization.NumberStyles.Integer;
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                style = System.Globalization.NumberStyles.AllowHexSpecifier;
                t = t.Substring(2);
            }
            if (!ulong.TryParse(t, style, System.Globalization.CultureInfo.InvariantCulture, out var uv))
                return false;
            if (negative)
            {
                if (uv > (ulong)long.MaxValue + 1) { value = long.MinValue; return true; }
                value = unchecked(-(long)uv);
            }
            else
            {
                value = uv > long.MaxValue ? unchecked((long)uv) : (long)uv;
            }
            return true;
        }

        /// <summary>
        /// Include specific message IDs for parsing in this context.
        /// </summary>
        public void IncludeMessages(params uint[] messageIds)
        {
            var invalidIds = messageIds.Where(id => !Metadata.MessagesDictionary.ContainsKey(id));
            if (invalidIds.Any())
            {
                throw new ArgumentException($"Invalid message ID(s): {string.Join(", ", invalidIds)}.");
            }

            if (messageIds.Length == 0)
            {
                foreach (var (_, message) in Metadata.MessagesDictionary)
                {
                    message.Include();
                }
            }
            else
            {
                foreach (var messageId in messageIds)
                {
                    Metadata.MessagesDictionary[messageId].Include();
                }
            }
        }

        /// <summary>
        /// Exclude specific message IDs from parsing in this context.
        /// </summary>
        public void ExcludeMessages(params uint[] messageIds)
        {
            var invalidIds = messageIds.Where(id => !Metadata.MessagesDictionary.ContainsKey(id));
            if (invalidIds.Any())
            {
                throw new ArgumentException($"Invalid message ID(s): {string.Join(", ", invalidIds)}.");
            }

            foreach (var messageId in messageIds)
            {
                Metadata.MessagesDictionary[messageId].Exclude();
            }
        }
    }
}
