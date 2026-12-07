using CatalogAPI.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CatalogAPI.Controllers;

[Route("api/[controller]")]
[ApiController]
public class CatalogDbController : ControllerBase
{
    private readonly CatalogDbContext _context;

    public CatalogDbController(CatalogDbContext context)
    {
        _context = context;
    }

    [HttpGet("get-all")]
    public async Task<ActionResult<IEnumerable<Product>>> GetAllProducts()
    {
        return await _context.Products.ToListAsync();
    }

    [HttpGet("get-by-id/{id}")]
    public async Task<ActionResult<Product>> GetProductById(int id)
    {
        var product = await _context.Products.FindAsync(id);

        if (product == null)
        {
            return NotFound();
        }

        return product;
    }

    [HttpPut("edit/{id}")]
    public async Task<IActionResult> EditProduct(int id, Product product)
    {
        if (id != product.Id)
        {
            return BadRequest();
        }

        _context.Entry(product).State = EntityState.Modified;

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            if (!_context.Products.Any(e => e.Id == id))
            {
                return NotFound();
            }
            throw;
        }

        return NoContent();
    }

    [HttpPost("create")]
    public async Task<ActionResult<Product>> CreateProduct(Product product)
    {
        _context.Products.Add(product);
        await _context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetProductById), new { id = product.Id }, product);
    }
    // GET api/CatalogDb/filter-by-price?price=600&op=sup
    // op = "sup" -> prix >= price ; op = "inf" -> prix <= price
    // Le filtre est écrit en LINQ : EF Core le traduit en clause SQL WHERE.
    [HttpGet("filter-by-price")]
    public async Task<ActionResult<IEnumerable<Product>>> FilterByPrice(decimal price, string op)
    {
        IQueryable<Product> query = _context.Products;

        switch (op.ToLower())
        {
            case "sup":
                query = query.Where(p => p.Price >= price);
                break;
            case "inf":
                query = query.Where(p => p.Price <= price);
                break;
            default:
                return BadRequest("op doit valoir 'sup' ou 'inf'.");
        }

        return await query.ToListAsync();
    }

    [HttpDelete("delete/{id}")]
    public async Task<IActionResult> DeleteProduct(int id)
    {
        var product = await _context.Products.FindAsync(id);
        if (product == null)
        {
            return NotFound();
        }

        _context.Products.Remove(product);
        await _context.SaveChangesAsync();

        return NoContent();
    }
}