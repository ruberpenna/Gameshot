namespace GameShot.Web.Models.Catalog;

/// <summary>
/// 게임 타이틀. 실제로 장바구니에 담기는 단위는 플랫폼·에디션·상태별 <see cref="ProductVariant"/>.
/// </summary>
public class Product
{
    public int Id { get; set; }

    public required string Title { get; set; }

    /// <summary>URL용 식별자 (예: far-cry-5-deluxe)</summary>
    public required string Slug { get; set; }

    public string? Publisher { get; set; }

    public DateOnly? ReleaseDate { get; set; }

    public string? Summary { get; set; }

    public string? Description { get; set; }

    /// <summary>wwwroot 기준 대표 이미지 경로</summary>
    public string? ThumbnailPath { get; set; }

    /// <summary>대표 이미지가 평평한 표지라서 화면에서 플랫폼별 게임 케이스 틀을 씌울지. 이미 패키지 사진이면 끈다</summary>
    public bool ShowCaseFrame { get; set; }

    public bool IsPublished { get; set; } = true;

    /// <summary>IGDB에서 가져온 게임이면 그 번호 (같은 게임을 두 번 가져오지 않게)</summary>
    public long? IgdbId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public int? GenreId { get; set; }
    public Genre? Genre { get; set; }

    public ICollection<ProductVariant> Variants { get; set; } = [];

    public ICollection<ProductImage> Images { get; set; } = [];

    /// <summary>발매일이 기준일 이후면 예약판매 상품</summary>
    public bool IsPreorder(DateOnly today) => ReleaseDate is { } date && date > today;
}
