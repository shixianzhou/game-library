namespace GameLibrary.Models;

/// <summary>
/// 一段已结算的游玩会话，用于统计页按月汇总时长。
/// StartedAt 存本地时间（与 PlaySession 一致），Seconds 为本次会话时长。
/// </summary>
public sealed class PlayRecord
{
    public Guid GameId { get; set; }
    public DateTime StartedAt { get; set; }
    public long Seconds { get; set; }
}
