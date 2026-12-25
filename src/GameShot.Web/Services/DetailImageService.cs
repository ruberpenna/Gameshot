using GameShot.Web.Data;
using GameShot.Web.Models.Catalog;
using Microsoft.EntityFrameworkCore;

namespace GameShot.Web.Services;

/// <summary>올린 파일 하나</summary>
public record ImageUpload(string FileName, Func<Stream> OpenRead);

/// <summary>상품 저장 폼에서 온 상세 이미지 변경</summary>
/// <param name="Added">새로 올린 파일</param>
/// <param name="Removed">지울 이미지 번호</param>
/// <param name="Order">화면에 보인 순서. 기존 이미지는 번호("12"), 새 이미지는 Added의 순번("new-0")</param>
public record DetailImageChanges(IReadOnlyList<ImageUpload> Added, IReadOnlyCollection<int> Removed, List<string> Order);

/// <summary>상품 화면 아래쪽에 나오는 상세 이미지의 추가·삭제·순서 (대표 이미지는 ProductAdminService)</summary>
public class DetailImageService(ApplicationDbContext db, IImageStorage storage)
{
    /// <summary>상품 하나에 넣을 수 있는 장수</summary>
    public const int MaxCount = 20;

    /// <summary>한 번 저장할 때 올릴 수 있는 상세 이미지 전체 크기</summary>
    public const long MaxBatchBytes = 50 * 1024 * 1024;

    /// <summary>추가·삭제·순서를 한꺼번에 저장한다. 파일 하나라도 문제가 있으면 아무것도 바꾸지 않는다.</summary>
    public async Task<AdminResult> SaveAsync(int productId, DetailImageChanges changes, CancellationToken ct = default)
    {
        var current = await db.ProductImages.Where(i => i.ProductId == productId).ToListAsync(ct);
        var removed = current.Where(i => changes.Removed.Contains(i.Id)).ToList();
        if (changes.Added.Count > 0 && current.Count - removed.Count + changes.Added.Count > MaxCount)
        {
            return AdminResult.Fail($"상세 이미지는 {MaxCount}장까지 넣을 수 있습니다.");
        }

        var added = new List<ProductImage>();
        foreach (var upload in changes.Added)
        {
            await using var content = upload.OpenRead();
            var saved = await storage.SaveProductImageAsync(content, upload.FileName, ct);
            if (!saved.Success)
            {
                DeleteFiles(added);
                return AdminResult.Fail($"{upload.FileName}: {saved.Error}");
            }
            added.Add(new ProductImage { ProductId = productId, Path = saved.Path! });
        }

        var arranged = Arrange(current.Except(removed), changes.Order, added);
        for (var n = 0; n < arranged.Count; n++)
        {
            arranged[n].SortOrder = n;
        }
        db.ProductImages.RemoveRange(removed);
        db.ProductImages.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 저장 버튼을 두 번 눌렀거나 다른 창에서 같은 이미지를 먼저 지운 경우
            db.ChangeTracker.Clear();
            DeleteFiles(added);
            return AdminResult.Fail("그사이 이미지가 바뀌었습니다. 지금 화면을 확인하고 다시 저장해 주세요.");
        }

        // 파일은 되돌릴 수 없으니 DB에 저장된 뒤에만 지운다
        DeleteFiles(removed);

        var done = new List<string>();
        if (added.Count > 0)
        {
            done.Add($"{added.Count}장 추가");
        }
        if (removed.Count > 0)
        {
            done.Add($"{removed.Count}장 삭제");
        }
        return AdminResult.Ok(done.Count == 0 ? "" : $"상세 이미지 {string.Join(", ", done)}.", productId);
    }

    /// <summary>
    /// 화면에서 정한 순서대로 늘어놓는다. 순서에 없는 이미지(그사이 다른 창에서 추가한 것 등)는 원래 순서대로 뒤에 둔다.
    /// </summary>
    public static List<ProductImage> Arrange(IEnumerable<ProductImage> current, List<string> order, IReadOnlyList<ProductImage>? added = null)
    {
        var keyed = current.OrderBy(i => i.SortOrder).ThenBy(i => i.Id).Select(i => (Key: $"{i.Id}", Image: i))
            .Concat((added ?? []).Select((image, n) => (Key: $"new-{n}", Image: image)));
        return [.. keyed.OrderBy(x => order.IndexOf(x.Key) is >= 0 and var at ? at : int.MaxValue).Select(x => x.Image)];
    }

    private void DeleteFiles(IEnumerable<ProductImage> images)
    {
        foreach (var image in images)
        {
            storage.Delete(image.Path);
        }
    }
}
