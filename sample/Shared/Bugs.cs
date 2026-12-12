using System;
using System.Collections.Generic;
using System.Linq;

namespace Sample;

/// <summary>
/// 意図的に仕込んだバグのスイッチ(concept §5.5)。環境変数 SAMPLE_BUGS(カンマ区切り)か、引数 --bugs で有効にする。
/// どのバグが入っているかは、StateScope の記録(system.yaml の labels)に正解として残す。
/// </summary>
public static class Bugs
{
    /// <summary>名前と、どこに仕込んであるか。</summary>
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["slow-display"] = "server: 表示端末への通知を 4 秒遅らせる(制限時間を超える表示の遅れ)",
        ["double-register"] = "server: 1回の登録で同じ番号を2件入れる(二重登録)",
        ["cancel-no-notify"] = "server: 取消を表示端末に通知しない(取消が表示に反映されない)",
        ["name-exception"] = "server: 名前に '!' を含むと例外で 500 を返す(特定の入力での例外)",
        ["flash-dialog"] = "reception: 登録の完了後に「エラー」ウィンドウを 0.3 秒だけ出す(一瞬だけ出るエラーダイアログ)",
        ["crash-input"] = "reception: 名前に '#' を含むと落ちる(クラッシュ)",
        ["race-number"] = "server: 番号を読んでから書くまでがロックの外で 0.3 秒あく(同時に登録すると同じ番号になる、競合)",
        ["stale-notify"] = "server: 登録の前に作った一覧を表示端末に通知する(表示とサーバーのデータが食い違う、1.6A)",
        ["recall-no-notify"] = "server: 続けて呼び出したときは表示端末に通知しない(1.5A)",
        ["cancel-reuse"] = "server: 取消のたびに番号の数を1つ戻す(取り消した後の受付が、待っている番号と同じ番号になる。順序のバグ、1.8A)",
        ["display-no-reconnect"] = "display: サーバーが起動し直した後につなぎ直さない(古い一覧のまま。起動し直しの扱いの誤り、試用 E の型)",
        ["slow-image"] = "server: 切り出しの画像の転送を 4 秒遅らせる(端末で画像が開くまでの期限を超える。2026-12-08)",
        ["crop-offset"] = "cropper: 縦の位置に横の位置を使って切り出す(依頼した範囲と違う画素を保存する)",
        ["cancel-uploads"] = "cropper: キャンセルでも今の範囲の切り出しを送る(画面はキャンセルなのにサーバーに保存される)",
        ["notice-loop"] = "reception: 起動の 1 秒後に「お知らせ」(モーダル)を出し、「後で」を押しても 0.7 秒後にまた出す(閉じても繰り返すお知らせ。1.45A)",
        ["name-check-modal"] ="reception: 名前に '!' を入れた時点で、入力の変更の処理の中でモーダルの「エラー」を出す(値の設定の呼び出しが戻らない形、S-8)",
    };

    private static HashSet<string>? _active;

    public static IReadOnlyCollection<string> Active => _active ?? new HashSet<string>();

    public static void Init(string[] args)
    {
        string? raw = Environment.GetEnvironmentVariable("SAMPLE_BUGS");
        int i = Array.IndexOf(args, "--bugs");
        if (i >= 0 && i + 1 < args.Length) raw = args[i + 1];
        _active = new HashSet<string>((raw ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    public static bool On(string name) => _active?.Contains(name) == true;

    public static string Arg(string[] args, string name, string fallback)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }
}
