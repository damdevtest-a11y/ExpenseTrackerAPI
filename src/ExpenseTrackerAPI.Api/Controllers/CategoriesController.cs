using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Categories;
using Microsoft.AspNetCore.Mvc;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/categories")]
public sealed class CategoriesController : ApiControllerBase
{
    private readonly ICategoryService _categories;

    public CategoriesController(ICategoryService categories)
    {
        _categories = categories;
    }

    /// <summary>The default and custom categories together. Archived ones only with includeArchived=true.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<List<CategoryResponse>>>> List(bool includeArchived = false) =>
        Reply(await _categories.ListAsync(includeArchived));

    /// <summary>One category.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiResponse<CategoryResponse>>> Get(Guid id) =>
        Reply(await _categories.GetAsync(id));

    /// <summary>Add your own category. 409 if the name is already used, in any letter case.</summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<CategoryResponse>>> Create(CreateCategoryRequest request) =>
        Reply(await _categories.CreateAsync(request), StatusCodes.Status201Created);

    /// <summary>Rename, recolor, archive or unarchive a category. Omitted fields are kept.</summary>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiResponse<CategoryResponse>>> Update(Guid id, UpdateCategoryRequest request) =>
        Reply(await _categories.UpdateAsync(id, request));

    /// <summary>Delete a category, or archive it if any expense or budget uses it. The outcome says which.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<DeleteCategoryResponse>>> Delete(Guid id) =>
        Reply(await _categories.DeleteAsync(id));
}
