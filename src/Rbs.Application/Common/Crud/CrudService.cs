using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Domain.Common;

namespace Rbs.Application.Common.Crud;

/// <summary>The generic operations a CrudController exposes.</summary>
public interface ICrudService<TDto, in TSave>
{
    Task<IReadOnlyList<TDto>> GetAllAsync(CancellationToken ct);
    Task<PagedResult<TDto>> GetPageAsync(PageQuery page, string? search, CancellationToken ct);
    Task<TDto> GetAsync(int id, CancellationToken ct);
    Task<TDto> CreateAsync(TSave request, CancellationToken ct);
    Task<TDto> UpdateAsync(int id, TSave request, CancellationToken ct);
    Task DeleteAsync(int id, CancellationToken ct);
}

public abstract class CrudService<TEntity, TDto, TSave>(IRbsDbContext db, ICurrentUser current) : ICrudService<TDto, TSave>
    where TEntity : class, new()
{
    private static readonly PropertyInfo? OutletProperty =
        typeof(IOutletOwned).IsAssignableFrom(typeof(TEntity)) ? typeof(TEntity).GetProperty(nameof(IOutletOwned.OutletId)) : null;

    private Func<TEntity, int>? _keyOf;

    protected IRbsDbContext Db => db;
    protected ICurrentUser Current => current;

    /// <summary>Name in "not found" messages, e.g. "Kitchen station".</summary>
    protected virtual string EntityName => typeof(TEntity).Name;

    /// <summary>The primary key, e.g. <c>p => p.PrinterId</c>.</summary>
    protected abstract Expression<Func<TEntity, int>> Key { get; }

    /// <summary>Entity to DTO; translated to SQL, so navigations used here are joined in the same query.</summary>
    protected abstract Expression<Func<TEntity, TDto>> Projection { get; }

    /// <summary>Copies the request onto a new or existing entity and enforces rules such as unique codes.</summary>
    protected abstract Task ApplyAsync(TEntity entity, TSave request, bool isNew, CancellationToken ct);

    /// <summary>Rows the current user may see: the current outlet for IOutletOwned entities, all rows otherwise.</summary>
    protected virtual IQueryable<TEntity> Scope(IQueryable<TEntity> query) => OutletProperty is null ? query : query.Where(InCurrentOutlet());

    protected virtual IQueryable<TEntity> Sort(IQueryable<TEntity> query) => query.OrderBy(Key);

    /// <summary>Filter for GetPageAsync's search text; no search by default.</summary>
    protected virtual IQueryable<TEntity> Search(IQueryable<TEntity> query, string search) => query;

    /// <summary>Runs before a delete: throw ConflictException while other rows still use this one.</summary>
    protected virtual Task BeforeDeleteAsync(TEntity entity, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Runs after every create, update and delete, e.g. to clear a cache.</summary>
    protected virtual Task AfterChangeAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task<IReadOnlyList<TDto>> GetAllAsync(CancellationToken ct) =>
        await Sort(Scope(db.Set<TEntity>().AsNoTracking())).Select(Projection).ToListAsync(ct);

    public async Task<PagedResult<TDto>> GetPageAsync(PageQuery page, string? search, CancellationToken ct)
    {
        var q = Scope(db.Set<TEntity>().AsNoTracking());
        if (!string.IsNullOrWhiteSpace(search)) q = Search(q, search.Trim());
        var total = await q.CountAsync(ct);
        var items = await Sort(q).Skip(page.Skip).Take(page.SafeSize).Select(Projection).ToListAsync(ct);
        return new PagedResult<TDto>(items, total, page.SafePage, page.SafeSize);
    }

    public async Task<TDto> GetAsync(int id, CancellationToken ct) =>
        await Scope(db.Set<TEntity>().AsNoTracking()).Where(HasKey(id)).Select(Projection).FirstOrDefaultAsync(ct)
        ?? throw new NotFoundException(EntityName, id);

    public async Task<TDto> CreateAsync(TSave request, CancellationToken ct)
    {
        var entity = new TEntity();
        OutletProperty?.SetValue(entity, current.OutletId);
        await ApplyAsync(entity, request, isNew: true, ct);
        db.Set<TEntity>().Add(entity);
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(ct);
        return await GetAsync(KeyOf(entity), ct);
    }

    public async Task<TDto> UpdateAsync(int id, TSave request, CancellationToken ct)
    {
        var entity = await FindAsync(id, ct);
        await ApplyAsync(entity, request, isNew: false, ct);
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var entity = await FindAsync(id, ct);
        await BeforeDeleteAsync(entity, ct);
        db.Set<TEntity>().Remove(entity);
        await db.SaveChangesAsync(ct);
        await AfterChangeAsync(ct);
    }

    /// <summary>The tracked entity, if the current user may see it.</summary>
    protected async Task<TEntity> FindAsync(int id, CancellationToken ct) =>
        await Scope(db.Set<TEntity>()).FirstOrDefaultAsync(HasKey(id), ct) ?? throw new NotFoundException(EntityName, id);

    protected int KeyOf(TEntity entity) => (_keyOf ??= Key.Compile())(entity);

    private Expression<Func<TEntity, bool>> HasKey(int id)
    {
        var key = Key; // read once: an expression-bodied Key builds a new lambda (with a new parameter) on every read
        return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(key.Body, Parameter(id)), key.Parameters);
    }

    private Expression<Func<TEntity, bool>> InCurrentOutlet()
    {
        var e = Expression.Parameter(typeof(TEntity), "e");
        return Expression.Lambda<Func<TEntity, bool>>(
            Expression.Equal(Expression.Property(e, OutletProperty!), Parameter(current.OutletId)), e);
    }

    // a field read on a constant object becomes a SQL parameter (like a captured variable), not an inlined literal
    private static MemberExpression Parameter<T>(T value) =>
        Expression.Field(Expression.Constant(new StrongBox<T>(value)), nameof(StrongBox<T>.Value));
}
