using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GameShot.Web.Data;

/// <summary>커밋 도중 연결이 끊겨 저장됐는지 알 수 없음. 다시 실행하면 두 번 처리될 수 있어 재시도하지 않는다.</summary>
public class CommitUnknownException(Exception inner)
    : Exception("커밋 도중 오류가 나서 저장 여부를 알 수 없습니다.", inner);

/// <summary>
/// 연결이 잠깐 끊기면 처음부터 다시 실행하는 트랜잭션 (EnableRetryOnFailure와 함께 쓴다).
/// 트랜잭션이 필요한 코드는 BeginTransactionAsync를 직접 부르지 말고 이걸 쓴다.
/// </summary>
public static class RetryableTransaction
{
    /// <param name="work">끝에서 <see cref="CommitOnceAsync"/>로 커밋한다. 커밋하지 않고 나오면 되돌려진다.</param>
    public static Task<T> InTransactionAsync<T>(this ApplicationDbContext db,
        Func<IDbContextTransaction, Task<T>> work, CancellationToken ct = default)
    {
        var attempt = 0;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0)
            {
                // 앞선 시도에서 추가한 객체가 남아 있으면 두 번 저장된다 (예: 주문이 두 건)
                db.ChangeTracker.Clear();
            }
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            return await work(tx);
        });
    }

    public static async Task CommitOnceAsync(this IDbContextTransaction tx, CancellationToken ct = default)
    {
        try
        {
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new CommitUnknownException(ex);
        }
    }
}
