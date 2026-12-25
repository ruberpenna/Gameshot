using GameShot.Web.Areas.Admin.Models;
using GameShot.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GameShot.Web.Areas.Admin.Controllers;

[Route("admin/products")]
public class ProductsController(
    ProductAdminService products, DetailImageService detailImages, CatalogService catalog, IImageStorage storage) : AdminController
{
    /// <summary>저장 한 번에 받을 크기: 상세 이미지 묶음 + 대표 이미지와 글 (Kestrel 기본값은 30MB)</summary>
    private const long MaxRequestBytes = DetailImageService.MaxBatchBytes + 10 * 1024 * 1024;

    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, int page = 1, CancellationToken ct = default)
    {
        ViewData["Q"] = q;
        return View(await products.ListAsync(q, page, ct));
    }

    [HttpGet("new")]
    public async Task<IActionResult> Create(CancellationToken ct) =>
        View("Edit", await BuildEditModel(null, new ProductForm(), null, ct));

    [HttpPost("new")]
    [RequestSizeLimit(MaxRequestBytes)]
    public Task<IActionResult> Create([Bind(Prefix = "Form")] ProductForm form, IFormFile? thumbnail,
        [Bind(Prefix = "Images")] DetailImagesForm images, CancellationToken ct) =>
        Save(null, form, thumbnail, images, ct);

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var product = await products.GetAsync(id, ct);
        return product is null ? NotFound() : View(await BuildEditModel(id, ProductForm.From(product), null, ct));
    }

    [HttpPost("{id:int}")]
    [RequestSizeLimit(MaxRequestBytes)]
    public Task<IActionResult> Edit(int id, [Bind(Prefix = "Form")] ProductForm form, IFormFile? thumbnail,
        [Bind(Prefix = "Images")] DetailImagesForm images, CancellationToken ct) =>
        Save(id, form, thumbnail, images, ct);

    [HttpPost("{id:int}/variants")]
    public async Task<IActionResult> AddVariant(int id, VariantForm form, CancellationToken ct)
    {
        var result = ModelState.IsValid
            ? await products.AddVariantAsync(id, form, ct)
            : AdminResult.Fail(FirstModelError());
        Flash(result.Success, result.Message);
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost("variants/{variantId:int}")]
    public async Task<IActionResult> UpdateVariant(int variantId, int productId, VariantForm form, CancellationToken ct)
    {
        var result = ModelState.IsValid
            ? await products.UpdateVariantAsync(variantId, form, ct)
            : AdminResult.Fail(FirstModelError());
        Flash(result.Success, result.Message);
        return RedirectToAction(nameof(Edit), new { id = productId });
    }

    /// <param name="id">새 상품이면 null</param>
    private async Task<IActionResult> Save(int? id, ProductForm form, IFormFile? thumbnail, DetailImagesForm images, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return await Retry(null);
        }
        var upload = await SaveThumbnail(thumbnail, ct);
        if (upload is { Success: false })
        {
            return await Retry(upload.Error);
        }
        var saved = id is null
            ? await products.CreateAsync(form, upload?.Path, ct)
            : await products.UpdateAsync(id.Value, form, upload?.Path, ct);
        if (!saved.Success)
        {
            if (upload is not null)
            {
                storage.Delete(upload.Path!); // 다시 고르게 되므로 쓰이지 않는 파일
            }
            return await Retry(saved.Message);
        }

        // 상품 정보는 이미 저장됐으므로, 상세 이미지가 잘못됐으면 그 이유만 따로 알린다
        var details = await detailImages.SaveAsync(saved.Id!.Value, images.ToChanges(), ct);
        Flash(true, details is { Success: true, Message.Length: > 0 } ? $"{saved.Message} {details.Message}" : saved.Message);
        if (!details.Success)
        {
            Flash(false, $"상세 이미지는 바꾸지 못했습니다. {details.Message}");
        }
        return RedirectToAction(nameof(Edit), new { id = saved.Id });

        // 입력한 내용을 그대로 두고 다시 보여준다. 고른 파일은 브라우저가 비우므로 알려준다
        async Task<IActionResult> Retry(string? error)
        {
            if (error is not null)
            {
                ModelState.AddModelError("", error);
            }
            if (thumbnail is not null || images.Added.Count > 0)
            {
                ModelState.AddModelError("", "아직 저장되지 않았습니다. 올릴 이미지 파일은 다시 골라 주세요.");
            }
            return View("Edit", await BuildEditModel(id, form, images, ct));
        }
    }

    private async Task<ImageSaveResult?> SaveThumbnail(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            return null;
        }
        await using var stream = file.OpenReadStream();
        return await storage.SaveProductImageAsync(stream, file.FileName, ct);
    }

    /// <param name="images">저장에 실패해 다시 보여줄 때, 화면에서 바꾸던 순서와 삭제 표시</param>
    private async Task<ProductEditViewModel> BuildEditModel(int? id, ProductForm form, DetailImagesForm? images, CancellationToken ct)
    {
        var product = id is null ? null : await products.GetAsync(id.Value, ct);
        return new ProductEditViewModel
        {
            Id = id,
            Form = form,
            ThumbnailPath = product?.ThumbnailPath,
            Images = [.. DetailImageService.Arrange(product?.Images ?? [], images?.Order ?? [])
                .Select(i => new DetailImageTile(i.Id, i.Path, images?.Removed.Contains(i.Id) == true))],
            Variants = product?.Variants.ToList() ?? [],
            Platforms = await catalog.GetPlatformsAsync(ct),
            Genres = await catalog.GetGenresAsync(ct),
        };
    }

    private string FirstModelError() =>
        ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault(m => m.Length > 0)
        ?? "입력값을 확인하세요.";
}
