using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

/// <summary>
/// モデルシーンの非同期ロードと描画ノードへの反映を管理するハブ。
/// </summary>
public partial class ModelEntitySceneHub : BaseHub
{
	#region Fields

	/// <summary>1フレームあたりのSceneロードに使える時間（ミリ秒）。</summary>
	private const long SceneLoadFrameBudgetMs = 400;

	/// <summary>Sceneロード待ちのキュー。</summary>
	private readonly Queue<SceneLoadQueueItem> _sceneLoadQueue = new();
	/// <summary>Entityごとの現在のロード要求。</summary>
	private readonly Dictionary<Guid, SceneLoadQueueItem> _pendingLoads = new();
	/// <summary>Sceneロードキューの排他制御用ロック。</summary>
	private readonly object _sceneLoadQueueLock = new();
	/// <summary>Sceneロードキューの処理中フラグ。</summary>
	private bool _isSceneLoadQueueRunning;
	/// <summary>Sceneロードの世代番号。取消し判定に使う。</summary>
	private long _sceneLoadGeneration;

	#endregion

	#region Properties

	#endregion

	#region Signals

	#endregion

	#region Lifecycle

	#endregion

	#region Events

	#endregion

	#region Methods

	/// <summary>
	/// モデル集合のシーンロードを準備する。
	/// </summary>
	/// <param name="modelEntities">シーンロード対象のモデル集合</param>
	/// <exception cref="ArgumentNullException">modelEntitiesがnullの場合</exception>
	public void PrepareLoads(IReadOnlyList<ModelEntity> modelEntities)
	{
		if (modelEntities == null)
		{
			throw new ArgumentNullException(nameof(modelEntities));
		}

		foreach (ModelEntity modelEntity in modelEntities)
		{
			if (modelEntity == null ||
				!Application.Model.Entity.Registry.IsRootConnected(modelEntity.Id) ||
				modelEntity.Node == null ||
				!GodotObject.IsInstanceValid(modelEntity.Node))
			{
				continue;
			}

			if (string.IsNullOrWhiteSpace(modelEntity.ScenePath))
			{
				UpdateModelStatus(modelEntity, ModelStatus.Loaded);
				continue;
			}

			QueueSceneLoad(modelEntity);
		}
	}

	/// <summary>
	/// 準備済みのシーンロードキューを開始する。
	/// </summary>
	public void StartPendingLoads()
	{
		lock (_sceneLoadQueueLock)
		{
			if (_isSceneLoadQueueRunning || _sceneLoadQueue.Count == 0)
			{
				return;
			}

			_isSceneLoadQueueRunning = true;
			_ = ProcessSceneLoadQueueAsync(_sceneLoadGeneration);
		}
	}

	/// <summary>
	/// 保留中のシーンロードを無効化し、完了済みロードのキャッシュをクリアする。
	/// </summary>
	public void CancelPendingLoads()
	{
		lock (_sceneLoadQueueLock)
		{
			foreach (SceneLoadQueueItem item in _pendingLoads.Values)
			{
				item.Cancelled = true;
				if (!item.IsFinishing)
				{
					SceneAssetLoader.ReleaseLoad(item.ScenePath);
				}
			}
			_pendingLoads.Clear();
			_sceneLoadQueue.Clear();
			_isSceneLoadQueueRunning = false;
			_sceneLoadGeneration++;
		}

		SceneAssetLoader.ClearCompletedCache();
	}

	/// <summary>
	/// 指定Entityの保留中ロードを取り消し、外部シーンの利用枠を解放する。
	/// </summary>
	/// <param name="entityIds">ロードを取り消すEntity識別子</param>
	public void CancelLoads(IReadOnlyCollection<Guid> entityIds)
	{
		if (entityIds == null || entityIds.Count == 0)
		{
			return;
		}

		var cancelledIds = new HashSet<Guid>(entityIds);
		var retainedItems = new Queue<SceneLoadQueueItem>();
		lock (_sceneLoadQueueLock)
		{
			foreach (Guid entityId in cancelledIds)
			{
				if (_pendingLoads.Remove(entityId, out SceneLoadQueueItem pending))
				{
					pending.Cancelled = true;
					if (!pending.IsFinishing)
					{
						SceneAssetLoader.ReleaseLoad(pending.ScenePath);
					}
				}
			}
			while (_sceneLoadQueue.Count > 0)
			{
				SceneLoadQueueItem item = _sceneLoadQueue.Dequeue();
				if (!cancelledIds.Contains(item.ModelEntity.Id))
				{
					retainedItems.Enqueue(item);
				}
			}

			while (retainedItems.Count > 0)
			{
				_sceneLoadQueue.Enqueue(retainedItems.Dequeue());
			}
		}
	}

	/// <summary>Entityを維持したままSceneを削除または差し替える。</summary>
	/// <param name="entity">変更するEntity</param>
	/// <param name="scenePath">新しいSceneパス。空文字の場合はSceneを削除する</param>
	public void ChangeScene(ModelEntity entity, string scenePath)
	{
		if (entity.ScenePath == scenePath)
		{
			return;
		}

		CancelLoads(new[] { entity.Id });
		entity.Node.DetachScene();
		entity.SetScenePath(scenePath);
		if (entity.Status != ModelStatus.Registered)
		{
			entity.ResetLoadState();
		}

		Application.Model.Property.Load.SyncParticles();
		PrepareLoads(new[] { entity });
		StartPendingLoads();
	}

	#endregion

	#region Helpers

	/// <summary>
	/// Sceneロードをキューへ追加する。
	/// </summary>
	private void QueueSceneLoad(ModelEntity modelEntity)
	{
		if (modelEntity == null || !Application.Model.Entity.Registry.IsRegistered(modelEntity.Id))
		{
			return;
		}

		// 実ファイルI/Oは直ちに要求し、完了確認だけをフレーム予算内で処理する。
		string scenePath = modelEntity.ScenePath;
		SceneAssetLoader.RequestLoad(scenePath);

		lock (_sceneLoadQueueLock)
		{
			var item = new SceneLoadQueueItem(modelEntity, scenePath, _sceneLoadGeneration);
			_pendingLoads.Add(modelEntity.Id, item);
			_sceneLoadQueue.Enqueue(item);
		}
	}

	/// <summary>
	/// Sceneロードキューを順次処理する。
	/// </summary>
	private async Task ProcessSceneLoadQueueAsync(long generation)
	{
		try
		{
			var stopwatch = Stopwatch.StartNew();
			while (true)
			{
				SceneLoadQueueItem nextItem;
				lock (_sceneLoadQueueLock)
				{
					if (generation != _sceneLoadGeneration)
					{
						return;
					}

					if (_sceneLoadQueue.Count == 0)
					{
						_isSceneLoadQueueRunning = false;
						return;
					}

					nextItem = _sceneLoadQueue.Dequeue();
				}

				if (nextItem.Generation != generation || nextItem.Cancelled)
				{
					continue;
				}

				if (IsActiveEntity(nextItem.ModelEntity))
				{
					if (!TryFinishSceneLoad(nextItem))
					{
						lock (_sceneLoadQueueLock)
						{
							if (generation == _sceneLoadGeneration && !nextItem.Cancelled)
							{
								_sceneLoadQueue.Enqueue(nextItem);
							}
						}
					}
				}
				else
				{
					CancelLoads(new[] { nextItem.ModelEntity.Id });
				}

				if (stopwatch.ElapsedMilliseconds >= SceneLoadFrameBudgetMs)
				{
					await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
					stopwatch.Restart();
				}
			}
		}
		catch (Exception exception)
		{
			Application.Log.Error($"ModelEntitySceneHub: scene load queue processing failed. {exception}");
		}
		finally
		{
			lock (_sceneLoadQueueLock)
			{
				if (generation == _sceneLoadGeneration)
				{
					_isSceneLoadQueueRunning = false;
				}
			}
		}
	}

	/// <summary>
	/// Sceneロード完了を判定し、完了していれば状態を更新する。
	/// </summary>
	private bool TryFinishSceneLoad(SceneLoadQueueItem item)
	{
		ModelEntity modelEntity = item.ModelEntity;
		try
		{
			if (!IsActiveEntity(modelEntity))
			{
				CancelLoads(new[] { modelEntity.Id });
				return true;
			}

			ModelNode modelNode = modelEntity.Node;
			if (modelNode == null || !IsInstanceValid(modelNode))
			{
				CancelLoads(new[] { modelEntity.Id });
				return true;
			}

			if (modelEntity.Status != ModelStatus.Loading)
			{
				UpdateModelStatus(modelEntity, ModelStatus.Loading);
			}

			if (item.Cancelled)
			{
				return true;
			}

			item.IsFinishing = true;
			SceneLoadResult result;
			try
			{
				result = SceneAssetLoader.TryFinishLoad(modelNode, item.ScenePath);
			}
			finally
			{
				item.IsFinishing = false;
			}
			if (item.Cancelled)
			{
				if (result == SceneLoadResult.InProgress)
				{
					SceneAssetLoader.ReleaseLoad(item.ScenePath);
				}
				return true;
			}
			if (result == SceneLoadResult.InProgress)
			{
				return false;
			}

			lock (_sceneLoadQueueLock)
			{
				if (_pendingLoads.TryGetValue(modelEntity.Id, out SceneLoadQueueItem current) && ReferenceEquals(current, item))
				{
					_pendingLoads.Remove(modelEntity.Id);
				}
			}
			if (!IsActiveEntity(modelEntity))
			{
				return true;
			}
			bool sceneLoaded = result == SceneLoadResult.Loaded;
			UpdateModelStatus(modelEntity, sceneLoaded ? ModelStatus.Loaded : ModelStatus.LoadFailed);
			return true;
		}
		catch (Exception exception)
		{
			lock (_sceneLoadQueueLock)
			{
				if (_pendingLoads.TryGetValue(modelEntity.Id, out SceneLoadQueueItem current) && ReferenceEquals(current, item))
				{
					_pendingLoads.Remove(modelEntity.Id);
				}
			}
			if (!item.Cancelled && IsActiveEntity(modelEntity) && modelEntity.Status == ModelStatus.Loading)
			{
				UpdateModelStatus(modelEntity, ModelStatus.LoadFailed);
			}
			Application.Log.Error($"ModelEntitySceneHub: failed to load model assets for entityId='{modelEntity.Id}', scene='{item.ScenePath}'. {exception}");
			return true;
		}
	}

	/// <summary>
	/// Entityが現在も有効（登録済み）か判定する。
	/// </summary>
	private static bool IsActiveEntity(ModelEntity modelEntity)
	{
		return modelEntity != null
			&& modelEntity.Status != ModelStatus.Disposed
			&& ReferenceEquals(Application.Model.Entity.Registry.Get(modelEntity.Id), modelEntity)
			&& Application.Model.Entity.Registry.IsRootConnected(modelEntity.Id)
			&& modelEntity.Node != null
			&& IsInstanceValid(modelEntity.Node);
	}

	/// <summary>
	/// Entityのロード状態を更新して通知する。
	/// </summary>
	private static void UpdateModelStatus(ModelEntity modelEntity, ModelStatus nextStatus)
	{
		if (modelEntity == null || modelEntity.Status == ModelStatus.Disposed)
		{
			return;
		}

		switch (nextStatus)
		{
			case ModelStatus.Loading:
				modelEntity.BeginLoading();
				break;
			case ModelStatus.Loaded:
				modelEntity.MarkLoaded();
				break;
			case ModelStatus.LoadFailed:
				modelEntity.MarkLoadFailed();
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(nextStatus), nextStatus, "Unsupported scene-load status transition.");
		}
	}

	/// <summary>
	/// Sceneロードキューの要素。
	/// </summary>
	private sealed class SceneLoadQueueItem
	{
		public SceneLoadQueueItem(ModelEntity modelEntity, string scenePath, long generation)
		{
			ModelEntity = modelEntity;
			ScenePath = scenePath;
			Generation = generation;
		}

		public ModelEntity ModelEntity { get; }
		/// <summary>要求時点のSceneパス。</summary>
		public string ScenePath { get; }
		/// <summary>要求が取り消されたかどうか。</summary>
		public bool Cancelled { get; set; }
		/// <summary>ロード完了処理を実行中かどうか。</summary>
		public bool IsFinishing { get; set; }

		public long Generation { get; }
	}

	#endregion
}