namespace GameShot.Web.Services.Igdb;

/// <summary>IGDB(게임 정보 DB) 접속 키. tools\set-igdb.ps1로 user-secrets와 운영 설정에 넣는다.</summary>
public class IgdbOptions
{
    public const string Section = "Igdb";

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
