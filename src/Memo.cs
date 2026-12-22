using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SkonDeck
{
    public sealed class MemoItem
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
        public DateTime Added { get; set; } = DateTime.Now;
    }

    /// <summary>오늘 메모·할 일. 이 컴퓨터의 %APPDATA%\skondeck\memo.json에만 둔다(설정 내보내기에 넣지 않음).</summary>
    internal static class MemoStore
    {
        public static string FilePath => Path.Combine(ConfigStore.Dir, "memo.json");
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public static List<MemoItem> Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new();
                return JsonSerializer.Deserialize<List<MemoItem>>(File.ReadAllText(FilePath), Options) ?? new();
            }
            catch (Exception ex)
            {
                Log.Write("메모 읽기 실패: " + ex.GetType().Name);
                return new();
            }
        }

        public static void Save(List<MemoItem> items)
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.Dir);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(items, Options), new System.Text.UTF8Encoding(false));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex)
            {
                Log.Write("메모 저장 실패: " + ex.GetType().Name);
            }
        }
    }
}
