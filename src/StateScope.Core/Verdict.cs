using System.Text.Json.Serialization;

namespace StateScope.Core;

/// <summary>ステップとシナリオの判定結果(concept §8)。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Verdict>))]
public enum Verdict
{
    /// <summary>合格。</summary>
    [JsonStringEnumMemberName("pass")] Pass,

    /// <summary>不合格: 最終状態の不一致、禁止状態、端末間の制約違反。</summary>
    [JsonStringEnumMemberName("fail")] Fail,

    /// <summary>要確認: どの状態にも当てはまらない未定義の状態。記録して続行する。</summary>
    [JsonStringEnumMemberName("review")] NeedsReview,

    /// <summary>中断: 到達失敗、または操作対象が見つからない・操作できない(U-5)。</summary>
    [JsonStringEnumMemberName("aborted")] Aborted,
}
