using System;
using Godot;
using System.Collections.Generic;

/// <summary>
/// モデルの実体（Entity）を表すクラス。ModelFactory で生成され、ModelNode（描画ノード）に対応する
/// </summary>
public class ModelEntity
{
    #region Fields

    /// <summary>子モデル実体を保持するための辞書</summary>
    private readonly Dictionary<Guid, ModelEntity> _children = new();
    /// <summary>このモデル実体に直接紐づくルートプロパティを保持するための辞書</summary>
    private readonly Dictionary<Guid, ModelProperty> _properties = new();
    /// <summary>モデルの配置位置</summary>
    private Vector3 _position;
    /// <summary>モデルの回転</summary>
    private Quaternion _rotation;
    /// <summary>モデルの表示状態</summary>
    private ModelVisibility _visibility;
    /// <summary>ツリー表示時の折り畳み状態</summary>
    private bool _isCollapsed;
    /// <summary>Viewport上のProperty OverlayTreeの表示状態</summary>
    private bool _isPropertyTreeVisible;
    /// <summary>モデルのロード状態</summary>
    private ModelStatus _status = ModelStatus.Unloaded;
    /// <summary>この実体に対応する描画用ノード</summary>
    private ModelNode _node;

    #endregion

    #region Properties

    /// <summary>モデル実体の一意識別子</summary>
    public Guid Id { get; }

    /// <summary>親モデル実体の識別子。Root 配下の場合は Guid.Empty</summary>
    public Guid ParentId { get; }

    /// <summary>モデル種別</summary>
    public string Type { get; private set; }

    /// <summary>表示名</summary>
    public string Name { get; private set; }

    /// <summary>座標変換後の配置位置</summary>
    public Vector3 Position
    {
        get => _position;
        set
        {
            if (_position == value)
            {
                return;
            }

            _position = value;
            if (_node != null && GodotObject.IsInstanceValid(_node))
            {
                _node.Position = value;
            }

            Application.Model.Entity.State.NotifyPosition(Id);
        }
    }

    /// <summary>座標変換後の回転</summary>
    public Quaternion Rotation
    {
        get => _rotation;
        set
        {
            if (_rotation == value)
            {
                return;
            }

            _rotation = value;
            if (_node != null && GodotObject.IsInstanceValid(_node))
            {
                _node.Quaternion = value;
            }

            Application.Model.Entity.State.NotifyRotation(Id);
        }
    }

    /// <summary>表示状態</summary>
    public virtual ModelVisibility Visibility
    {
        get => _visibility;
        set
        {
            if (_visibility == value)
            {
                return;
            }

            _visibility = value;
            Application.Model.Entity.State.NotifyVisibility(Id);
        }
    }

    /// <summary>ツリー表示時の初期折り畳み状態</summary>
    public virtual bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (_isCollapsed == value)
            {
                return;
            }

            _isCollapsed = value;
            Application.Model.Entity.State.NotifyCollapsed(Id);
        }
    }

    /// <summary>Viewport上のProperty OverlayTreeを表示するかどうか。変更はUiPropertyHub経由で行う。</summary>
    public bool IsPropertyTreeVisible
    {
        get => _isPropertyTreeVisible;
        set
        {
            if (_isPropertyTreeVisible == value)
            {
                return;
            }

            _isPropertyTreeVisible = value;
            Application.Model.Entity.State.NotifyPropertyTreeVisible(Id);
        }
    }

    /// <summary>ツリー表示に使うアイコンID</summary>
    public string IconId { get; private set; }

    /// <summary>読み込み対象シーンのパス</summary>
    public string ScenePath { get; private set; }

    /// <summary>ModelEntityの現在状態を取得する。</summary>
    public ModelStatus Status => _status;

    /// <summary>Visibility設定と親階層から導出した、このモデルの実効表示状態を取得する。</summary>
    public bool IsVisible => ModelVisibilityResolver.ResolveIsVisible(this);

    /// <summary>この実体に対応する描画用ノード</summary>
    public ModelNode Node
    {
        get => _node;
        set
        {
            _node = value;
            if (_node == null || !GodotObject.IsInstanceValid(_node))
            {
                return;
            }

            // ノードの生成・再接続時もEntityが保持する配置状態を正本として同期する。
            _node.Position = _position;
            _node.Quaternion = _rotation;
        }
    }

    /// <summary>親実体を参照するためのプロパティ</summary>
    public ModelEntity Parent => ParentId != Guid.Empty ? Application.Model.Entity.Registry.Get(ParentId) : null;

    /// <summary>子実体の一覧を返す</summary>
    public IReadOnlyCollection<ModelEntity> Children => _children.Values;

    /// <summary>このモデル実体に直接紐づくルートプロパティの一覧を返す</summary>
    public IReadOnlyCollection<ModelProperty> Properties => _properties.Values;

    /// <summary>このモデル実体に紐づくルートプロパティと、その全子孫プロパティの総数を返す</summary>
    public int PropertyCountRecursive
    {
        get
        {
            int count = 0;
            foreach (ModelProperty property in _properties.Values)
            {
                count += CountPropertyRecursive(property);
            }

            return count;
        }
    }

    #endregion

    #region Constructors

    /// <summary>
    /// モデル実体を生成する
    /// </summary>
    public ModelEntity(
        Guid id,
        Guid parentId,
        string type,
        string name,
        Vector3 position,
        Quaternion rotation,
        ModelVisibility visibility,
        bool isCollapsed,
        string iconId,
        string scenePath,
        bool isPropertyTreeVisible = false)
    {
        _isPropertyTreeVisible = isPropertyTreeVisible;
        Id = id;
        ParentId = parentId;
        Type = type ?? string.Empty;
        Name = name ?? string.Empty;
        _position = position;
        _rotation = rotation;
        _visibility = visibility;
        _isCollapsed = isCollapsed;
        IconId = iconId ?? string.Empty;
        ScenePath = scenePath ?? string.Empty;
    }

    /// <summary>
    /// 最小情報からモデル実体を生成する
    /// </summary>
    public ModelEntity(Guid id, Guid parentId, string name)
        : this(
            id,
            parentId,
            string.Empty,
            name,
            Vector3.Zero,
            Quaternion.Identity,
            ModelVisibility.Inherit,
            false,
            string.Empty,
            string.Empty)
    {
    }

    #endregion

    #region Methods

    /// <summary>
    /// Registry登録前の初期化状態へ遷移する。
    /// </summary>
    public void InitializeForRegistration()
    {
        TransitionStatus(ModelStatus.Initialized, ModelStatus.Unloaded);
    }

    /// <summary>
    /// 初期化済みEntityをRegistry登録状態へ遷移する。
    /// </summary>
    public void MarkRegistered()
    {
        TransitionStatus(ModelStatus.Registered, ModelStatus.Initialized);
    }

    /// <summary>
    /// Sceneロード開始状態へ遷移する。
    /// </summary>
    public void BeginLoading()
    {
        TransitionStatus(ModelStatus.Loading, ModelStatus.Registered);
    }

    /// <summary>
    /// Sceneロード完了状態へ遷移する。
    /// </summary>
    /// <exception cref="InvalidOperationException">ScenePathが設定されているのにLoadingを経由せず完了しようとした場合</exception>
    public void MarkLoaded()
    {
        if (_status == ModelStatus.Registered && !string.IsNullOrWhiteSpace(ScenePath))
        {
            throw new InvalidOperationException(
                $"ModelEntity '{Id}' cannot skip Loading when ScenePath is configured.");
        }

        TransitionStatus(ModelStatus.Loaded, ModelStatus.Registered, ModelStatus.Loading);
    }

    /// <summary>
    /// Sceneを再ロードできるよう、登録済みEntityのロード状態を初期化する。
    /// </summary>
    public void ResetLoadState()
    {
        TransitionStatus(
            ModelStatus.Registered,
            ModelStatus.Loading,
            ModelStatus.Loaded,
            ModelStatus.LoadFailed);
    }

    /// <summary>登録済みEntityのSceneパスを更新する。</summary>
    internal void SetScenePath(string scenePath)
    {
        ScenePath = scenePath ?? throw new ArgumentNullException(nameof(scenePath));
    }

    /// <summary>モデル種別、名前、アイコンIDを更新する。</summary>
    /// <param name="type">新しいモデル種別。nullは変更なし。</param>
    /// <param name="name">新しいモデル名。nullは変更なし。</param>
    /// <param name="iconId">新しいアイコンID。nullは変更なし。</param>
    internal void SetMetadata(string type, string name, string iconId)
    {
        bool changed = false;
        if (type != null && Type != type)
        {
            Type = type;
            changed = true;
        }

        if (name != null && Name != name)
        {
            Name = name;
            changed = true;
        }

        if (iconId != null && IconId != iconId)
        {
            IconId = iconId;
            changed = true;
        }

        if (changed)
        {
            Application.Model.Entity.State.NotifyMetadata(Id);
        }
    }

    /// <summary>
    /// Sceneロード失敗状態へ遷移する。
    /// </summary>
    public void MarkLoadFailed()
    {
        TransitionStatus(ModelStatus.LoadFailed, ModelStatus.Loading);
    }

    /// <summary>
    /// 登録済みEntityを破棄状態へ遷移する。
    /// </summary>
    public void MarkDisposed()
    {
        TransitionStatus(
            ModelStatus.Disposed,
            ModelStatus.Registered,
            ModelStatus.Loading,
            ModelStatus.Loaded,
            ModelStatus.LoadFailed);
    }

    /// <summary>
    /// 子モデル実体を登録する。同一 Id の重複登録は無視する。
    /// </summary>
    /// <param name="child">追加対象の子モデル実体</param>
    public void AttachEntity(ModelEntity childEntity)
    {
        if (childEntity == null)
        {
            return;
        }

        if (_children.ContainsKey(childEntity.Id))
        {
            return;
        }

        _children.Add(childEntity.Id, childEntity);
    }

    /// <summary>
    /// 子モデル実体の登録を解除する。
    /// </summary>
    /// <param name="childEntity">解除対象の子モデル実体</param>
    public void DetachEntity(ModelEntity childEntity)
    {
        if (childEntity == null)
        {
            return;
        }

        _children.Remove(childEntity.Id);
    }

    /// <summary>
    /// プロパティをモデル実体に紐付ける
    /// </summary>
    /// <param name="property">追加対象のプロパティ</param>
    public void AttachProperty(ModelProperty property)
    {
        if (property == null)
        {
            return;
        }

        if (_properties.ContainsKey(property.Id))
        {
            return;
        }

        _properties.Add(property.Id, property);
    }

    /// <summary>
    /// プロパティの紐付けを解除する
    /// </summary>
    /// <param name="property">解除対象のプロパティ</param>
    public void DetachProperty(ModelProperty property)
    {
        if (property == null)
        {
            return;
        }

        _properties.Remove(property.Id);
    }

    /// <summary>
    /// 子モデル一覧およびプロパティ一覧をクリアする
    /// </summary>
    public void Clear()
    {
        _children.Clear();
        _properties.Clear();
    }

	/// <summary>
	/// モデルの表示/非表示を切り替える。
	/// </summary>
	public void ToggleVisibility()
	{
		if (!Application.Model.Entity.Registry.IsRegistered(Id))
		{
			Application.Log.Warn($"ModelEntity: toggle target is not registered. entityId='{Id}'");
			return;
		}

		var command = new SetModelEntityVisibilityCommand(
			[Id],
			ModelVisibilityResolver.GetNextVisibility(Visibility));
		Application.Command.Execute(command);
	}

    #endregion

	#region Helpers

    /// <summary>
    /// プロパティ自身と全子孫プロパティの数を数える
    /// </summary>
    private static int CountPropertyRecursive(ModelProperty property)
    {
        int count = 1;
        foreach (ModelProperty child in property.Children)
        {
            count += CountPropertyRecursive(child);
        }

        return count;
    }

    /// <summary>
    /// 許可された状態遷移だけを実行し、状態変更を通知する。
    /// </summary>
    /// <param name="nextStatus">遷移先の状態</param>
    /// <param name="allowedPreviousStatuses">遷移を許可する現在状態</param>
    /// <exception cref="InvalidOperationException">現在状態から遷移できない場合</exception>
    private void TransitionStatus(ModelStatus nextStatus, params ModelStatus[] allowedPreviousStatuses)
    {
        if (_status == nextStatus)
        {
            return;
        }

        if (Array.IndexOf(allowedPreviousStatuses, _status) < 0)
        {
            throw new InvalidOperationException(
                $"Invalid ModelEntity status transition for '{Id}': '{_status}' -> '{nextStatus}'.");
        }

        _status = nextStatus;
        if (Application.Model.Entity.Registry.IsRegistered(Id))
        {
            Application.Model.Entity.State.NotifyStatus(Id);
        }
    }

    #endregion
}