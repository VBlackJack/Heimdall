/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using Heimdall.Core.Discovery;

namespace Heimdall.App.Tests.Fakes;

internal sealed class InMemoryNetworkKnowledgeBaseStore : INetworkKnowledgeBaseStore
{
    private NetworkKnowledgeBase _knowledgeBase;

    public InMemoryNetworkKnowledgeBaseStore(NetworkKnowledgeBase? initialKnowledgeBase = null)
    {
        _knowledgeBase = initialKnowledgeBase ?? KnowledgeBaseManager.CreateEmpty();
    }

    public TaskCompletionSource<bool>? LoadGate { get; set; }

    public NetworkKnowledgeBase Current => _knowledgeBase;

    public async Task<NetworkKnowledgeBase> LoadAsync()
    {
        if (LoadGate is not null)
        {
            await LoadGate.Task;
        }

        return _knowledgeBase;
    }

    public Task SaveAsync(NetworkKnowledgeBase knowledgeBase)
    {
        _knowledgeBase = knowledgeBase;
        return Task.CompletedTask;
    }

    public Task<NetworkKnowledgeBase> UpdateAsync(Func<NetworkKnowledgeBase, NetworkKnowledgeBase> change)
    {
        _knowledgeBase = change(_knowledgeBase);
        return Task.FromResult(_knowledgeBase);
    }
}
