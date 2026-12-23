using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EverythingToolbar.Core.Data;
using EverythingToolbar.Core.Search;

namespace EverythingToolbar.App.Search
{
    public sealed class EverythingItemsProvider : IItemsProvider<SearchResult>
    {
        private readonly IEverythingClient _client;
        private readonly SearchQuery _query;

        // Listed one after the other; together they hold the results of _query.
        private readonly IReadOnlyList<SearchQuery> _groups;
        private readonly List<int> _groupCounts = [];
        private readonly Regex _typedWords;
        private IList<SearchResult>? _firstPage;

        private int _inFlightCount;
        public bool IsBusy => Volatile.Read(ref _inFlightCount) > 0;

        public event PropertyChangedEventHandler? PropertyChanged;

        public EverythingItemsProvider(
            IEverythingClient client,
            SearchQuery query,
            IReadOnlyList<SearchQuery> groups,
            string searchTerm
        )
        {
            _client = client;
            _query = query;
            _groups = groups;

            var words = searchTerm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _typedWords = new Regex(
                string.Join("|", words.OrderByDescending(word => word.Length).Select(Regex.Escape)),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            );
        }

        public Task<int> FetchCount(int pageSize, bool isAsync, CancellationToken cancellationToken) =>
            TrackBusyState(FetchCountCore(pageSize, isAsync, cancellationToken));

        private async Task<int> FetchCountCore(int pageSize, bool isAsync, CancellationToken cancellationToken)
        {
            if (_groups.Count == 1)
                return await QueryCount(_query, pageSize, isAsync, cancellationToken);

            _firstPage = await FetchRangeCore(0, pageSize, isAsync, cancellationToken);

            // Counting the remaining groups one by one would take longer than counting everything at once.
            return _groupCounts.Count == _groups.Count
                ? _groupCounts.Sum()
                : await QueryCount(_query, pageSize, isAsync, cancellationToken);
        }

        public Task<IList<SearchResult>> FetchRange(
            int startIndex,
            int pageSize,
            bool isAsync,
            CancellationToken cancellationToken
        ) => TrackBusyState(FetchRangeCore(startIndex, pageSize, isAsync, cancellationToken));

        private async Task<IList<SearchResult>> FetchRangeCore(
            int startIndex,
            int pageSize,
            bool isAsync,
            CancellationToken cancellationToken
        )
        {
            if (_groups.Count == 1)
                return await QueryRange(_query, startIndex, pageSize, isAsync, cancellationToken);

            var items = new List<SearchResult>(pageSize);
            var groupStart = 0;
            for (var i = 0; i < _groups.Count && items.Count < pageSize; i++)
            {
                if (i == _groupCounts.Count)
                {
                    var count = await QueryCount(_groups[i], pageSize, isAsync, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    // Another page may have counted this group in the meantime.
                    if (i == _groupCounts.Count)
                        _groupCounts.Add(count);
                }

                // Negative when files of the previous group were deleted after it was counted.
                var offset = Math.Max(0, startIndex + items.Count - groupStart);
                if (offset < _groupCounts[i])
                {
                    var range = await QueryRange(_groups[i], offset, pageSize, isAsync, cancellationToken);
                    items.AddRange(range.Take(pageSize - items.Count).Select(HighlightTypedWords));
                }

                groupStart += _groupCounts[i];
            }

            return items;
        }

        // Everything also highlights the terms that only define the group, such as the folder of the apps.
        private SearchResult HighlightTypedWords(SearchResult result) =>
            result with
            {
                HighlightedPath = result.HighlightedPath.Replace("*", ""),
                HighlightedFileName = _typedWords.Replace(result.HighlightedFileName.Replace("*", ""), "*$0*"),
            };

        // The token cannot interrupt a query already in flight, but it does stop a superseded
        // one from ever starting.
        private Task<int> QueryCount(SearchQuery query, int pageSize, bool isAsync, CancellationToken token) =>
            isAsync
                ? _client.QueryCountAsync(query, pageSize, token)
                : Task.FromResult(_client.QueryCountSync(query, pageSize, token));

        private Task<IList<SearchResult>> QueryRange(
            SearchQuery query,
            int startIndex,
            int pageSize,
            bool isAsync,
            CancellationToken token
        ) =>
            isAsync
                ? _client.QueryRangeAsync(query, startIndex, pageSize, token)
                : Task.FromResult(_client.QueryRangeSync(query, startIndex, pageSize, token));

        public bool TryFetchCachedFirstPage(out IList<SearchResult> items)
        {
            if (_groups.Count == 1)
                return _client.TryReadCachedFirstPage(_query, out items);

            items = _firstPage ?? [];
            return _firstPage != null;
        }

        private async Task<T> TrackBusyState<T>(Task<T> task)
        {
            if (task.IsCompleted)
                return await task;

            if (Interlocked.Increment(ref _inFlightCount) == 1)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBusy)));

            try
            {
                return await task;
            }
            finally
            {
                if (Interlocked.Decrement(ref _inFlightCount) == 0)
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBusy)));
            }
        }
    }
}
