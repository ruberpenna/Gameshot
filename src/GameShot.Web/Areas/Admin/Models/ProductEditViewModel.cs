using GameShot.Web.Models.Catalog;
using GameShot.Web.Services;

namespace GameShot.Web.Areas.Admin.Models;

public class ProductEditViewModel
{
    /// <summary>새 상품이면 null</summary>
    public int? Id { get; init; }
    public required ProductForm Form { get; init; }
    public string? ThumbnailPath { get; init; }
    public required IReadOnlyList<DetailImageTile> Images { get; init; }
    public required IReadOnlyList<ProductVariant> Variants { get; init; }
    public required IReadOnlyList<Platform> Platforms { get; init; }
    public required IReadOnlyList<Genre> Genres { get; init; }

    public bool IsNew => Id is null;
}

/// <summary>상세 이미지 칸 하나 (_DetailImageTile)</summary>
/// <param name="Id">아직 저장하지 않은 새 이미지면 null</param>
/// <param name="Removed">삭제를 고른 채 저장에 실패해 다시 보여주는 경우</param>
public record DetailImageTile(int? Id, string Path, bool Removed = false);

/// <summary>상품 저장 폼의 상세 이미지 입력 (name="Images.…")</summary>
public class DetailImagesForm
{
    public List<IFormFile> Added { get; set; } = [];
    public List<int> Removed { get; set; } = [];
    public List<string> Order { get; set; } = [];

    public DetailImageChanges ToChanges() =>
        new([.. Added.Select(f => new ImageUpload(f.FileName, f.OpenReadStream))], Removed, Order);
}
