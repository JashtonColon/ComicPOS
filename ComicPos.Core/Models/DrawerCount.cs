namespace ComicPos.Core.Models;

// One count of the cash drawer (2026-12-04): at opening and at closing the
// worker types how many of each bill is in it. End of Day compares the
// closing count with opening + cash sales to show over/short.
public class DrawerCount
{
    public int Id { get; set; }
    public DateTime CountedAt { get; set; } = DateTime.Now;
    public bool IsClose { get; set; }        // false = opening count
    public string? WorkerName { get; set; }

    public int Hundreds { get; set; }
    public int Fifties { get; set; }
    public int Twenties { get; set; }
    public int Tens { get; set; }
    public int Fives { get; set; }
    public int Twos { get; set; }
    public int Ones { get; set; }
    public decimal Coins { get; set; }       // a dollar amount: nobody counts pennies one by one

    // Get-only, so EF doesn't store it: always the sum of the columns above.
    public decimal Total => Hundreds * 100m + Fifties * 50m + Twenties * 20m + Tens * 10m + Fives * 5m + Twos * 2m + Ones + Coins;
}
