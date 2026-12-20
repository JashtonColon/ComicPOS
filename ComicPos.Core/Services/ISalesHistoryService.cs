using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

public interface ISalesHistoryService
{
    List<SaleLine> GetHistoryForSeries(string seriesNameSearch);
    List<string> GetSeriesWithSales();
    List<Issue> GetIssuesWithSales(string seriesName);
    List<SaleLine> GetSalesForIssue(int issueId);
    List<SaleLine> GetHistoryForCustomer(int customerId);
    List<Sale> GetSalesOn(DateOnly day);
    List<Sale> GetSalesForCustomer(int customerId);
}
