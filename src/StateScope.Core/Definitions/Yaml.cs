using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace StateScope.Core.Definitions;

/// <summary>定義ファイル(YAML)の読み込み。項目名は camelCase。知らない項目はエラーにする(書き間違いを見逃さない)。</summary>
public static class Yaml
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithTypeConverter(new ExpectValueConverter())
        .WithTypeConverter(new DialogHandleConverter())
        .WithTypeConverter(new PickMapConverter())
        .WithTypeConverter(new CellConverter())
        .Build();

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections | DefaultValuesHandling.OmitDefaults)
        .DisableAliases()
        .Build();

    /// <summary>
    /// 定義を YAML に書く(デスクトップの設定画面の保存)。null・空の一覧・既定値の項目は書かない。
    /// 元のファイルのコメントと並びは残らない([仮案-26])。
    /// </summary>
    public static string Serialize<T>(T value) => Serializer.Serialize(value);

    public static T Parse<T>(string text, string sourceName)
    {
        try
        {
            return Deserializer.Deserialize<T>(text) ?? throw new DefinitionException($"{sourceName}: file is empty");
        }
        catch (YamlException e)
        {
            var inner = e.InnerException is null ? "" : $" ({e.InnerException.Message})";
            throw new DefinitionException($"{sourceName}:{e.Start.Line}:{e.Start.Column}: {e.Message}{inner}");
        }
    }

    /// <summary>1.45A(D-1): ダイアログの扱い。<c>allow</c> / <c>off</c> の 1 語か、wait / do / max / allow / off の対応表。</summary>
    private sealed class DialogHandleConverter : IYamlTypeConverter
    {
        // 対応表は同じ規則(camelCase、知らない項目は誤り)で読む。この変換器を通すと自分に戻るので、この変換器の無い読み手で読む
        private static readonly IDeserializer Inner = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithTypeConverter(new ExpectValueConverter())
            .WithTypeConverter(new PickMapConverter())
            .Build();

        public bool Accepts(Type type) => type == typeof(DialogHandleDef);

        public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
        {
            if (parser.TryConsume<Scalar>(out var scalar))
                return scalar.Value switch
                {
                    "allow" => new DialogHandleDef { Allow = true },
                    "off" => new DialogHandleDef { Off = true },
                    _ => throw new YamlException(scalar.Start, scalar.End, $"dialog handling '{scalar.Value}' must be allow or off, or a map such as {{ wait: 30s }} or {{ do: {{ click: <element> }} }}"),
                };
            var f = Inner.Deserialize<DialogHandleFields>(parser) ?? new DialogHandleFields();
            return new DialogHandleDef { Wait = f.Wait, Do = f.Do, Max = f.Max, Allow = f.Allow, Off = f.Off };
        }

        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) =>
            throw new NotSupportedException();

        private sealed class DialogHandleFields
        {
            public string? Wait { get; set; }
            public ActionDef? Do { get; set; }
            public int? Max { get; set; }
            public bool Allow { get; set; }
            public bool Off { get; set; }
        }
    }

    /// <summary>1.68A: 1 つの値(名前)か、条件の対応表。条件は <see cref="ItemPick"/> の 1 行の文字にする。</summary>
    private static string PickOrText(IParser parser)
    {
        if (parser.TryConsume<Scalar>(out var one)) return one.Value;
        var start = parser.Consume<MappingStart>();
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var k = parser.Consume<Scalar>();
            if (!parser.TryConsume<Scalar>(out var v)) throw new YamlException(k.Start, k.End, $"'{k.Value}' must be a single value");
            if (!map.TryAdd(k.Value, v.Value)) throw new YamlException(k.Start, k.End, $"'{k.Value}' is written twice");
        }
        try { return ItemPick.FromMap(map).ToString(); }
        catch (FormatException e) { throw new YamlException(start.Start, start.End, e.Message); }
    }

    private sealed class PickMapConverter : IYamlTypeConverter
    {
        public bool Accepts(Type type) => type == typeof(PickMap);

        public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
        {
            if (parser.TryConsume<Scalar>(out var none)) return string.IsNullOrEmpty(none.Value) ? null : throw new YamlException(none.Start, none.End, "write element: item");
            parser.Consume<MappingStart>();
            var map = new PickMap();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var k = parser.Consume<Scalar>();
                if (!map.TryAdd(k.Value, PickOrText(parser))) throw new YamlException(k.Start, k.End, $"'{k.Value}' is written twice");
            }
            return map;
        }

        // 条件は 1 行の文字のまま書く(読み直すと同じ条件になる)
        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) => serializer(new Dictionary<string, string>((PickMap)value!));
    }

    private sealed class CellConverter : IYamlTypeConverter
    {
        public bool Accepts(Type type) => type == typeof(CellDef);

        public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
        {
            parser.Consume<MappingStart>();
            var cell = new CellDef();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var k = parser.Consume<Scalar>();
                switch (k.Value)
                {
                    case "row": cell.Row = PickOrText(parser); break;
                    case "column": cell.Column = parser.Consume<Scalar>().Value; break;
                    default: throw new YamlException(k.Start, k.End, $"unknown cell field '{k.Value}' (use row and column)");
                }
            }
            return cell;
        }

        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
        {
            var c = (CellDef)value!;
            var map = new Dictionary<string, string> { ["column"] = c.Column };
            if (c.Row.Length > 0) map["row"] = c.Row;
            serializer(map);
        }
    }

    private sealed class ExpectValueConverter : IYamlTypeConverter
    {
        public bool Accepts(Type type) => type == typeof(ExpectValue);

        public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
        {
            if (parser.TryConsume<Scalar>(out var scalar))
                return IsNullScalar(scalar) ? new ExpectValue { IsNull = true } : new ExpectValue { Equal = scalar.Value };
            // 1.15A(G-9): リストは項目と順序の完全一致
            if (parser.Accept<SequenceStart>(out _))
                return new ExpectValue { List = ReadList(parser, rootDeserializer) };

            var map = (Dictionary<string, object?>?)rootDeserializer(typeof(Dictionary<string, object?>)) ?? new();
            var v = new ExpectValue();
            foreach (var (key, value) in map)
            {
                if (key == "list") { v.List = value is List<object?> l ? l.Select(x => x?.ToString() ?? "").ToList() : throw new FormatException("expect field 'list' must be a list"); continue; }
                if (value is not (string or null))
                    throw new YamlException(parser.Current?.Start ?? Mark.Empty, parser.Current?.End ?? Mark.Empty,
                        $"expect field '{key}' must be a single value (write a list directly as the expected value: key: [a, b])");
                var raw = (string?)value;
                switch (key)
                {
                    case "equal": v.Equal = raw; break;
                    case "isNull": v.IsNull = Bool(raw, key); break;
                    case "pattern": v.Pattern = raw; break;
                    case "min": v.Min = Num(raw, key); break;
                    case "max": v.Max = Num(raw, key); break;
                    case "ignore": v.Ignore = Bool(raw, key); break;
                    case "contains": v.Contains = raw; break;
                    case "notContains": v.NotContains = raw; break;
                    case "duplicates": v.Duplicates = Bool(raw, key); break;
                    case "empty": v.Empty = Bool(raw, key); break;
                    default:
                        throw new YamlException(parser.Current?.Start ?? Mark.Empty, parser.Current?.End ?? Mark.Empty,
                            $"unknown expect field '{key}' (use equal, pattern, min, max, ignore, contains, notContains, duplicates, empty, isNull, list; or write a list [a, b] for an exact list)");
                }
            }
            return v;
        }

        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) =>
            throw new NotSupportedException();

        private static List<string> ReadList(IParser parser, ObjectDeserializer rootDeserializer)
        {
            var items = (List<object?>?)rootDeserializer(typeof(List<object?>)) ?? new();
            if (items.Any(x => x is not (string or null)))
                throw new FormatException("an expected list must contain single values only");
            return items.Select(x => (string?)x ?? "").ToList();
        }

        private static bool IsNullScalar(Scalar s) =>
            s.Style == ScalarStyle.Plain && s.Value is "" or "~" or "null" or "Null" or "NULL";

        private static bool Bool(string? raw, string key) =>
            bool.TryParse(raw, out var b) ? b : throw new FormatException($"expect field '{key}' must be true or false");

        private static double Num(string? raw, string key) =>
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : throw new FormatException($"expect field '{key}' must be a number");
    }
}

/// <summary>定義ファイルの読み込み・検証の誤り。メッセージは「ファイル:行:列: 内容」。</summary>
public sealed class DefinitionException(string message) : Exception(message);
