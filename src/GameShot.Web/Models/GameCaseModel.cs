namespace GameShot.Web.Models;

/// <summary>표지에 플랫폼별 게임 케이스 틀을 씌워 보여준다 (_GameCase)</summary>
public record GameCaseModel(string Src, string Alt, string? PlatformName, bool Lazy = false);
