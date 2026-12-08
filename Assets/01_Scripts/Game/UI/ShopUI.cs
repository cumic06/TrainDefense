using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using DG.Tweening;
using Cumic;
using Cumic.Events;
using TrainDefense.Game.Datas;
using TrainDefense.Game.Events;
using TrainDefense.Game.Manager;
using TrainDefense.Game.RunSave;
using TrainDefense.Game.Tutorial;
using TrainDefense.Localize;

namespace TrainDefense.Game.UI
{
    public class ShopUI : MonoBehaviour, IRunStateSection
    {
        #region Fields
        [SerializeField]
        [Tooltip("상점 패널이 내려오기 시작하는 y. 참조 해상도가 1080이라 1200이면 화면 위 완전히 밖")]
        private float shopMoveStartPosY = 1200f;
        [SerializeField]
        [Tooltip("상점 패널이 멈추는 y(제자리)")]
        private float shopMoveEndPosY;
        [SerializeField]
        private float shopMoveInterval = 1f;
        [SerializeField]
        [Tooltip("상점 패널이 멈출 때 살짝 넘쳤다 돌아오는 정도. 1.1은 2200px 이동에서 61px(11ms)이라 눈에 안 보였다")]
        private float panelOvershoot = 4f;

        [SerializeField]
        private Image backgroundImage;
        [SerializeField]
        [Tooltip("카드가 놓인 판. 아래쪽 가장자리(기차 그림과의 구분선)에 스탯 팝업을 걸쳐 띄운다")]
        private RectTransform offerBoardRect;
        [SerializeField]
        private ShopButtonUI shopButtonUI;
        [SerializeField]
        private GameObject groupCoin;

        [Header("Item Drop-In Settings")]
        [SerializeField]
        [Tooltip("버튼이 떨어지기 시작하는 높이(위쪽으로의 오프셋, px)")]
        private float itemDropHeight = 250f;
        [SerializeField]
        [Tooltip("버튼 한 개가 제자리로 떨어지는 시간(초)")]
        private float itemDropDuration = 0.35f;
        [SerializeField]
        [Tooltip("버튼이 순차적으로 등장하는 간격(초)")]
        private float itemDropStagger = 0.07f;
        [SerializeField]
        [Tooltip("상점 배경과 코인 표시가 서서히 나타나고 사라지는 시간(초)")]
        private float uiFadeDuration = 0.25f;

        [Header("Offer Slots")]
        [SerializeField]
        [Tooltip("역 상점에 제시되는 판매 슬롯 수. 구매한 상품은 슬롯에서 사라지고, 리롤로만 전체 재추첨된다")]
        private int offerSlotCount = 5;
        [SerializeField]
        private ShopOfferSlotUI offerSlotPrefab;
        [SerializeField]
        private ShopOfferPricing offerPricing = new();

        [Header("Turret Slot")]
        [SerializeField]
        [Tooltip("헤더에 포탑 칸 수(보유/최대)를 표시하는 텍스트. 자리가 꽉 차면 회색 카드의 이유를 설명한다")]
        private TextMeshProUGUI turretSlotText;
        [SerializeField]
        [Tooltip("포탑 칸이 꽉 찼을 때 칸 수 텍스트에 적용할 색상")]
        private Color turretSlotFullColor = Color.red;

        [Header("Reroll")]
        [SerializeField]
        [Tooltip("이번 역 상점의 슬롯 전체를 다시 추첨하는 버튼")]
        private Button rerollButton;
        [SerializeField]
        private TextMeshProUGUI rerollLabelText;
        [SerializeField]
        [Tooltip("보유 코인이 부족할 때 리롤 비용 텍스트에 적용할 색상")]
        private Color rerollInsufficientColor = Color.red;
        [SerializeField]
        [Tooltip("리롤 비용 표기 크기(라벨 대비 배율)")]
        private float rerollCostFontScale = 0.5f;
        [SerializeField]
        [Tooltip("리롤 비용 앞 코인 아이콘 크기(라벨 대비 배율)")]
        private float rerollCoinIconFontScale = 0.58f;
        #endregion

        private RectTransform _rectTransform;
        private CanvasGroup _coinGroup;
        private CanvasGroup _backgroundGroup;
        private CanvasGroup _panelGroup;
        private ShopTrainPreviewUI _trainPreview;
        // 카드·기차 프리뷰의 포탑을 꾹 누르면 뜨는 스탯 팝업(상점 공용 1개). 최초 사용 시 생성한다.
        private TrainDetailPopupUI _trainDetailPopup;
        private const string TRAIN_DETAIL_POPUP_PATH = "Prefabs/UI/TrainDetailPopup";
        private const string SHOP_TUTORIAL_ID = "shopTutorial";
        private GridLayoutGroup _itemGrid;
        private RectTransform _itemGridRect;
        private RectTransform[] _itemRects;
        private Vector2[] _itemFinalPositions;

        private readonly List<ShopOfferSlotUI> _offerSlotUIs = new();

        private int _currentRerollCost;
        // 이번 상점의 할인 전 첫 리롤 비용. 상점이 열릴 때 고정되고, 리롤 비용 인상의 기준이 된다.
        private int _firstRerollCost;
        // 영구 강화의 무료 새로고침 횟수. 상점이 열릴 때마다 채워지고, 남아 있는 동안은 코인 차감·비용 인상 없이 리롤한다.
        private int _freeRerollsLeft;
        // 이어하기로 되살릴 리롤 상태(저장 당시 비용·남은 무료 횟수). 다음 상점 열기가 한 번 소비한다.
        private int? _pendingRerollCost;
        private int? _pendingFreeRerollsLeft;
        private string _rerollLabelPrefix;
        private Color _rerollLabelOriginalColor;
        private Color _turretSlotOriginalColor;

        // 상점 튜토리얼이 끝난 프레임. 그 프레임의 시작 버튼 클릭은 출발이 아니라 튜토리얼 종료로 본다.
        private int _shopTutorialCompletedFrame = -1;

        private bool isShopOpen = false;
        public bool IsShopOpen => isShopOpen;

        // 상점 수리 버튼이 다른 상품과 같은 가격표(역 인상 포함)를 쓴다.
        public int GetRepairPrice(float missingHp) => offerPricing.GetRepairPrice(missingHp);

        private void Awake()
        {
            _rectTransform = GetComponent<RectTransform>();
            _itemGrid = GetComponentInChildren<GridLayoutGroup>(true);
            if (_itemGrid != null)
            {
                _itemGridRect = _itemGrid.GetComponent<RectTransform>();
            }
        }

        private void Start()
        {
            // 업그레이드가 실제로 적용된 이후에만 상점 UI를 갱신하기 위해 UpgradeAppliedEvent를 구독
            shopButtonUI.OnClickShopButton += _ShopOpenHandler;
            GameEventSystem.Subscribe<UpgradeAppliedEvent>(OnUpgradeApplied);
            GameEventSystem.Subscribe<InspectionStartEvent>(_OnInspectionStart);
            GameEventSystem.Subscribe<ChangeCoinUIEvent>(_OnChangeCoin);
            GameEventSystem.Subscribe<GameEndEvent>(_OnGameEnd);
            GameEventSystem.Subscribe<TutorialCompleteEvent>(_OnTutorialComplete);
            RunSaveManager.Instance?.RegisterSection(this);

            if (rerollButton != null)
            {
                rerollButton.onClick.AddListener(_OnRerollButtonClick);

                if (rerollLabelText == null)
                    rerollLabelText = rerollButton.GetComponentInChildren<TextMeshProUGUI>(true);
            }

            if (rerollLabelText != null)
            {
                _rerollLabelPrefix = rerollLabelText.text;
                _rerollLabelOriginalColor = rerollLabelText.color;
            }

            if (turretSlotText != null)
                _turretSlotOriginalColor = turretSlotText.color;

            // 코드가 글자를 넣는 화면이라, 아랍어처럼 오른쪽→왼쪽 언어에서 글 방향이 맞도록 아래 글자를 맡긴다.
            LocalizeFontSwitcher.RegisterDirectionInChildren(turretSlotText);

            // 코드가 채우는 문구라 LocalizeText처럼 자동 갱신되지 않는다 — 언어가 바뀌면 직접 다시 그린다.
            Localization.OnLanguageChanged += _RefreshTurretSlotText;
        }

        private void OnDestroy()
        {
            shopButtonUI.OnClickShopButton -= _ShopOpenHandler;
            GameEventSystem.Unsubscribe<UpgradeAppliedEvent>(OnUpgradeApplied);
            GameEventSystem.Unsubscribe<InspectionStartEvent>(_OnInspectionStart);
            GameEventSystem.Unsubscribe<ChangeCoinUIEvent>(_OnChangeCoin);
            GameEventSystem.Unsubscribe<GameEndEvent>(_OnGameEnd);
            GameEventSystem.Unsubscribe<TutorialCompleteEvent>(_OnTutorialComplete);
            RunSaveManager.Instance?.UnregisterSection(SectionId);
            Localization.OnLanguageChanged -= _RefreshTurretSlotText;
        }

        #region Run Save — 리롤 상태 섹션
        // 진열(품목)은 TriChoiceManager가 들고 있어 그쪽 섹션이 저장하고, 리롤 비용·무료 횟수는 이 UI만 알아 여기서 저장한다.
        public string SectionId => "shop_session";

        [System.Serializable]
        private class SessionPayload
        {
            public int rerollCost;
            public int freeRerollsLeft;
        }

        public string Capture()
        {
            return JsonUtility.ToJson(new SessionPayload { rerollCost = _currentRerollCost, freeRerollsLeft = _freeRerollsLeft });
        }

        public void Restore(string json)
        {
            var payload = JsonUtility.FromJson<SessionPayload>(json);

            if (payload == null)
                return;

            _pendingRerollCost = payload.rerollCost;
            _pendingFreeRerollsLeft = payload.freeRerollsLeft;
        }
        #endregion

        private void OnUpgradeApplied(UpgradeAppliedEvent upgradeAppliedEvent)
        {
            foreach (var slotUI in _offerSlotUIs)
            {
                if (slotUI != null && slotUI.gameObject.activeSelf)
                    slotUI.Refresh();
            }
        }

        private void _OnInspectionStart(InspectionStartEvent inspectionStartEvent)
        {
            // 역 도착 시점에 새로 추첨. (상점은 역당 1회 — 닫으면 바로 출발이라 재오픈은 없다)
            // 리롤 비용은 상점이 열릴 때마다(맵 선택 상점 포함) 이번 방문의 첫 비용으로 초기화된다.
            // _currentRerollCost는 할인 전 기준값이고, 스킬 트리 할인은 표시·차감할 때 _GetDiscountedRerollCost로 적용한다.
            _firstRerollCost = offerPricing.GetFirstRerollCost();
            // 이어하기 직후 첫 열기는 저장 당시 리롤 상태를 이어받는다 — 떠나던 상점 그대로.
            _currentRerollCost = _pendingRerollCost ?? _firstRerollCost;
            _freeRerollsLeft = _pendingFreeRerollsLeft ?? offerPricing.GetFreeRerollCount();
            _pendingRerollCost = null;
            _pendingFreeRerollsLeft = null;
            _RebuildOfferSlots();
            _RefreshRerollUI();
            _RefreshTurretSlotText();

            if (!isShopOpen)
            {
                _OpenShop();
                shopButtonUI.gameObject.SetActive(true);
            }
        }

        private void _ShopOpenHandler()
        {
            // 같은 버튼이 상점 열기와 출발(닫기)을 겸하므로 action으로 구분해 남긴다.
            AnalyticsManager.LogCustomEvent("shop_button_click",
                ("action", isShopOpen ? "depart" : "open"),
                ("station_count", StageManager.Instance != null ? StageManager.Instance.TotalInspectionPassedCount : 0),
                ("map_number", StageManager.Instance != null ? StageManager.Instance.CurrentMapNumber : 0),
                ("station_in_map", StageManager.Instance != null ? StageManager.Instance.CurrentStationInMap : 0));

            if (isShopOpen)
            {
                // 상점 튜토리얼 마지막 스텝은 시작 버튼을 눌러 끝낸다. 그 클릭으로 바로 출발하면 첫 상점에서
                // 아무것도 못 사고 떠나므로, 튜토리얼만 닫고 상점에 남긴다.
                if (_IsShopTutorialClick())
                {
                    return;
                }

                // 시작 버튼을 여기서 끄면 _CloseShop이 async void라 첫 await에 바로 돌아와,
                // 패널이 미끄러지기 시작하는 프레임에 버튼만 사라진다. 끄는 것은 _CloseShop이 한다.
                _CloseShop();
            }
            else
            {
                _OpenShop();
            }
        }

        // 시작 버튼 클릭이 상점 튜토리얼을 끝내는 클릭인지. 버튼의 onClick 리스너 순서에 따라 튜토리얼이
        // 이 핸들러보다 먼저 완료될 수도 있어, 진행 중이거나 같은 프레임에 막 끝난 경우를 모두 잡는다.
        private bool _IsShopTutorialClick()
        {
            if (_shopTutorialCompletedFrame == Time.frameCount)
            {
                return true;
            }

            var tutorial = TutorialManager.Instance;

            return tutorial != null && tutorial.IsActive && tutorial.CurrentSequenceId == SHOP_TUTORIAL_ID;
        }

        private void _OnTutorialComplete(TutorialCompleteEvent tutorialCompleteEvent)
        {
            if (tutorialCompleteEvent.SequenceId == SHOP_TUTORIAL_ID)
                _shopTutorialCompletedFrame = Time.frameCount;
        }

        private async void _OpenShop()
        {
            if (isShopOpen)
            {
                return;
            }

            gameObject.SetActive(true);

            _SetCoinGroupVisible(true);

            if (_rectTransform == null)
            {
                _rectTransform = GetComponent<RectTransform>();
            }

            // 슬라이드인 동안 버튼이 제자리에 보이지 않도록 미리 숨겨둠
            _PrepareItemsHidden();
            _PrepareButtonsHidden();

            // 1) 테이블·선로·기차를 먼저 깔고, 그 위로 상점 패널(카드)이 내려온다
            _SetBackgroundVisible(true, uiFadeDuration);

            // 기차는 배경 자식이라 배경이 꺼져 있는 동안 비활성이고, 그 상태에서는 OnEnable이 안 돌아
            // InspectionStartEvent를 놓친다. 배경을 켠 지금 직접 표시를 요청한다.
            _GetTrainPreview()?.ShowNow();
            _GetTrainPreview()?.SetDetailPopup(_GetTrainDetailPopup());

            // 닫을 때는 제자리에서 옅어지기만 하므로, 내려올 위치는 열 때 직접 세운다.
            _SetPanelVisible(true, 0f);
            _rectTransform.anchoredPosition = new Vector2(_rectTransform.anchoredPosition.x, shopMoveStartPosY);

            // 끝에서 살짝 넘쳤다 돌아오게 해서 '슉' 미끄러지는 느낌을 없앤다.
            // 패널이 커서 기본 overshoot(1.7)은 과하므로 낮춰 쓴다.
            await _rectTransform.DOAnchorPosY(shopMoveEndPosY, shopMoveInterval)
                .SetEase(Ease.OutBack, panelOvershoot)
                .SetUpdate(true);

            // 2) 패널이 자리잡은 뒤 버튼들을 위에서 순차적으로 떨어뜨림
            _PlayItemsDropIn();
            _PlayButtonsPopIn();

            isShopOpen = true;

            // 첫 상점 방문 안내. 카드·버튼이 떨어지는 연출이 끝난 뒤 보이도록 첫 스텝에 DelayBefore를 둔다.
            // 이미 본 튜토리얼이면 TutorialService가 알아서 거절한다.
            if (TutorialManager.Instance != null)
                TutorialManager.Instance.StartTutorial(SHOP_TUTORIAL_ID);
        }

        /// <summary>
        /// 버튼들의 최종 배치 위치를 확정·캐싱한 뒤, 슬라이드인 동안 보이지 않도록
        /// 위쪽으로 올리고 scale 0으로 숨겨둔다.
        /// GridLayoutGroup이 위치를 자동 제어하므로 위치 확정 후 Grid를 꺼서
        /// 이후 DOTween이 위치를 제어하도록 한다.
        /// </summary>
        private void _PrepareItemsHidden()
        {
            if (_itemGrid == null || _itemGridRect == null || _itemGridRect.childCount == 0)
            {
                return;
            }

            // 1) GridLayoutGroup으로 각 버튼의 최종 배치 위치를 확정
            //    활성화 직후 호출되므로 상위 레이아웃까지 강제 갱신해 첫 진입에서도 정확한 좌표를 얻음
            _itemGrid.enabled = true;
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_itemGridRect);

            // Grid의 모든 자식(판매 슬롯)을 대상으로 위치를 캐싱한다.
            int count = _itemGridRect.childCount;
            _itemRects = new RectTransform[count];
            _itemFinalPositions = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                _itemRects[i] = (RectTransform)_itemGridRect.GetChild(i);
                _itemFinalPositions[i] = _itemRects[i].anchoredPosition;
            }

            // 2) Grid를 꺼서 트윈이 위치를 덮어쓰지 않도록 함
            _itemGrid.enabled = false;

            // 3) 위로 올린 뒤 scale 0으로 숨김(마스크가 없어 위에 떠 있으면 보이므로)
            for (int i = 0; i < count; i++)
            {
                _itemRects[i].DOKill();
                _itemRects[i].anchoredPosition = _itemFinalPositions[i] + Vector2.up * itemDropHeight;
                _itemRects[i].localScale = Vector3.zero;
            }
        }

        /// <summary>
        /// 미리 숨겨둔 버튼들을 위쪽에서 하나씩 순차적으로 떨어뜨리는 등장 연출.
        /// </summary>
        private void _PlayItemsDropIn()
        {
            if (_itemRects == null)
            {
                return;
            }

            for (int i = 0; i < _itemRects.Length; i++)
            {
                var rect = _itemRects[i];
                var finalPos = _itemFinalPositions[i];

                rect.DOAnchorPos(finalPos, itemDropDuration)
                    .SetDelay(i * itemDropStagger)
                    .SetEase(Ease.OutBack)
                    .SetUpdate(true)
                    .OnStart(() => rect.localScale = Vector3.one);
            }
        }

        /// <summary>
        /// 시작·다시 뽑기 버튼은 패널 자식이라 슬라이드인에 그대로 딸려 내려온다.
        /// 카드처럼 미리 숨겨뒀다가 패널이 자리잡은 뒤 등장시킨다.
        /// 자리는 그대로 두고 크기만 쓴다(버튼 위치는 따로 정한 값이라 흔들지 않는다).
        /// </summary>
        private void _PrepareButtonsHidden()
        {
            foreach (var button in _GetPanelButtons())
            {
                button.DOKill();
                button.localScale = Vector3.zero;
            }
        }

        /// <summary>
        /// 카드가 다 떨어진 뒤 버튼을 제자리에서 튀어나오게 한다.
        /// </summary>
        private void _PlayButtonsPopIn()
        {
            float delay = _itemRects != null ? _itemRects.Length * itemDropStagger : 0f;

            foreach (var button in _GetPanelButtons())
            {
                button.DOScale(Vector3.one, itemDropDuration)
                    .SetDelay(delay)
                    .SetEase(Ease.OutBack)
                    .SetUpdate(true);
            }
        }

        // 패널 바로 아래에 놓인 버튼 전부(시작·새로고침·수리·일시정지). 카드는 Group_ShopItemButton 안이라 해당하지 않는다.
        private IEnumerable<Transform> _GetPanelButtons()
        {
            foreach (Transform child in transform)
            {
                if (child.TryGetComponent<Button>(out _))
                    yield return child;
            }
        }

        /// <summary>
        /// 상점 패널(카드·버튼)을 통째로 옅게 하거나 되돌린다. duration이 0이면 즉시 적용한다.
        /// </summary>
        private void _SetPanelVisible(bool visible, float duration)
        {
            if (_panelGroup == null)
            {
                _panelGroup = GetComponent<CanvasGroup>();
                if (_panelGroup == null)
                {
                    _panelGroup = gameObject.AddComponent<CanvasGroup>();
                }
            }

            _panelGroup.DOKill();

            // 나갈 때 제자리에서 옅어지기만 하므로 패널은 안 보일 때도 화면 위에 그대로 있다.
            // 알파만 내리면 보이지 않는 버튼이 클릭을 먹으므로 입력도 같이 끊는다.
            _panelGroup.interactable = visible;
            _panelGroup.blocksRaycasts = visible;

            if (duration <= 0f)
            {
                _panelGroup.alpha = visible ? 1f : 0f;
                return;
            }

            _panelGroup.DOFade(visible ? 1f : 0f, duration).SetUpdate(true);
        }

        /// <summary>
        /// 상점 배경을 서서히 띄우거나 지운다.
        /// ★ Image.DOFade가 아니라 CanvasGroup을 쓰는 이유: 배경 아래 선로·기차가 자식이라
        ///   Image 색만 바꾸면 배경만 옅어지고 선로가 어두운 화면에 그대로 남는다.
        /// </summary>
        private void _SetBackgroundVisible(bool visible, float duration)
        {
            if (backgroundImage == null)
            {
                return;
            }

            if (_backgroundGroup == null)
            {
                _backgroundGroup = backgroundImage.GetComponent<CanvasGroup>();
                if (_backgroundGroup == null)
                {
                    _backgroundGroup = backgroundImage.gameObject.AddComponent<CanvasGroup>();
                }
            }

            _backgroundGroup.DOKill();

            if (visible)
            {
                backgroundImage.gameObject.SetActive(true);
                _backgroundGroup.alpha = 0f;
                _backgroundGroup.DOFade(1f, duration).SetUpdate(true);
            }
            else
            {
                _backgroundGroup.DOFade(0f, duration).SetUpdate(true)
                    .OnComplete(() => backgroundImage.gameObject.SetActive(false));
            }
        }

        /// <summary>
        /// 배경(선로) 아래에 있는 기차 프리뷰를 찾아 캐시한다. 없으면 null.
        /// </summary>
        private ShopTrainPreviewUI _GetTrainPreview()
        {
            if (_trainPreview == null && backgroundImage != null)
            {
                _trainPreview = backgroundImage.GetComponentInChildren<ShopTrainPreviewUI>(true);
            }

            return _trainPreview;
        }

        /// <summary>
        /// 코인 표시를 서서히 띄우거나 지운다. CanvasGroup이 없으면 붙여서 쓴다.
        /// </summary>
        private void _SetCoinGroupVisible(bool visible)
        {
            if (groupCoin == null)
            {
                return;
            }

            if (_coinGroup == null)
            {
                _coinGroup = groupCoin.GetComponent<CanvasGroup>();
                if (_coinGroup == null)
                {
                    _coinGroup = groupCoin.AddComponent<CanvasGroup>();
                }
            }

            _coinGroup.DOKill();

            if (visible)
            {
                groupCoin.SetActive(true);
                _coinGroup.alpha = 0f;
                _coinGroup.DOFade(1f, uiFadeDuration).SetUpdate(true);
            }
            else
            {
                _coinGroup.DOFade(0f, uiFadeDuration).SetUpdate(true)
                    .OnComplete(() => groupCoin.SetActive(false));
            }
        }

        private async void _CloseShop()
        {
            if (!isShopOpen)
            {
                return;
            }

            isShopOpen = false;

            // 나갈 때는 움직이지 않고 패널·배경이 제자리에서 함께 옅어진다.
            // (버튼은 패널 자식이라 같이 사라지므로, 끄는 것은 다 옅어진 뒤에 한다)
            _SetPanelVisible(false, uiFadeDuration);
            _SetBackgroundVisible(false, uiFadeDuration);
            await UniTask.Delay(Mathf.RoundToInt(uiFadeDuration * 1000f), DelayType.UnscaledDeltaTime);

            shopButtonUI.gameObject.SetActive(false);
            _SetCoinGroupVisible(false);

            // 스테이지 선택용 상점이라면 전투로 복귀하지 않고 스테이지 선택 UI로 전환되어야 하므로
            // InspectionEndEvent 발행 전에 대기 여부를 먼저 확인한다.
            bool stageSelectionPending = StageManager.Instance != null
                && StageManager.Instance.IsStageSelectionPending;

            GameEventSystem.Publish(new InspectionEndEvent());

            if (!stageSelectionPending)
            {
                // 상점 퇴장 연출(상점 오브젝트가 뒤로 슬라이드되며 사라짐)이 끝난 뒤 전투를 재개한다.
                if (TimelineManager.Instance != null)
                    TimelineManager.Instance.StartShopExitTimeline(() => GameEventSystem.Publish(new EngageStartEvent()));
                else
                    GameEventSystem.Publish(new EngageStartEvent());
            }
        }

        // 상점이 열린 채 판이 끝나면(일시정지 → 포기) 결과창 뒤에 상점이 그대로 비친다.
        // 퇴장 연출·전투 재개 없이 패널·배경·코인만 거둔다.
        private void _OnGameEnd(GameEndEvent gameEndEvent)
        {
            if (!isShopOpen)
            {
                return;
            }

            isShopOpen = false;
            _SetPanelVisible(false, uiFadeDuration);
            _SetBackgroundVisible(false, uiFadeDuration);
            _SetCoinGroupVisible(false);
        }

        // 판매 슬롯(offerSlotCount개) 전체를 현재 상태 기준으로 새로 추첨한다. (역 도착 + 리롤)
        private void _RebuildOfferSlots()
        {
            if (TriChoiceManager.Instance == null)
                return;

            // 전체 재추첨이므로 카드별 랜덤 캐시(엘리트 부여 스킬 등)를 비우고 새로 뽑는다.
            // ★ 표시 중인 상품을 유지한 채 Clear하면 표시된 스킬과 실제 부여 스킬이 어긋나므로
            //   반드시 모든 슬롯을 다시 채우는 이 경로에서만 호출한다.
            TriChoiceManager.Instance.ClearSelectedChoiceData();

            _EnsureOfferSlots();

            var entries = TriChoiceManager.Instance.GetShopChoices(offerSlotCount);

            for (int i = 0; i < _offerSlotUIs.Count; i++)
            {
                if (i < entries.Count && entries[i]?.Option != null)
                    _offerSlotUIs[i].SetOffer(new ShopOffer(entries[i].Option, offerPricing));
                else
                    _offerSlotUIs[i].SetEmpty();
            }
        }

        // 슬롯 UI는 최초 1회만 프리팹에서 생성해 계속 재사용한다. (역마다 파괴/재생성하지 않음)
        private void _EnsureOfferSlots()
        {
            if (_offerSlotUIs.Count >= offerSlotCount)
                return;

            var slotPrefab = _GetOfferSlotPrefab();

            if (slotPrefab == null || _itemGridRect == null)
                return;

            while (_offerSlotUIs.Count < offerSlotCount)
            {
                var slotUI = Instantiate(slotPrefab, _itemGridRect);
                slotUI.Initialize(_OnOfferPurchased, _GetTrainDetailPopup());
                _offerSlotUIs.Add(slotUI);
            }
        }

        // 팝업은 루트 캔버스 맨 위에 둔다 — 상점 패널·배경(기차 프리뷰)과 형제 순서가 달라 어느 쪽 자식이어도 한쪽에 가린다.
        private TrainDetailPopupUI _GetTrainDetailPopup()
        {
            if (_trainDetailPopup != null)
                return _trainDetailPopup;

            var popupPrefab = Resources.Load<TrainDetailPopupUI>(TRAIN_DETAIL_POPUP_PATH);
            var canvas = GetComponentInParent<Canvas>();

            if (popupPrefab == null || canvas == null)
            {
                Debug.LogError($"ShopUI: 스탯 팝업을 만들 수 없습니다 (Resources/{TRAIN_DETAIL_POPUP_PATH} 또는 캔버스 없음).");
                return null;
            }

            _trainDetailPopup = Instantiate(popupPrefab, canvas.rootCanvas.transform);
            _trainDetailPopup.transform.SetAsLastSibling();
            _trainDetailPopup.SetDividerLine(offerBoardRect);
            _trainDetailPopup.gameObject.SetActive(false);
            return _trainDetailPopup;
        }

        private ShopOfferSlotUI _GetOfferSlotPrefab()
        {
            if (offerSlotPrefab != null)
                return offerSlotPrefab;

            // 프리팹 미배선 안전망. 정상 경로는 인스펙터 배선이므로 경고로 알린다.
            var loadedPrefab = Resources.Load<ShopOfferSlotUI>("Prefabs/UI/ShopOfferSlot");

            if (loadedPrefab == null)
                Debug.LogError("ShopUI: offerSlotPrefab이 배선되지 않았고 Resources/Prefabs/UI/ShopOfferSlot도 없습니다.");
            else
                Debug.LogWarning("ShopUI: offerSlotPrefab 미배선 — Resources 폴백을 사용합니다.");

            return loadedPrefab;
        }

        // 구매 직후: 구매한 슬롯은 비우고(교체 없음), 나머지 슬롯은 무효화·가격 변화를 반영한다.
        // 새 상품은 리롤(전체 재추첨)로만 채워진다.
        private void _OnOfferPurchased(ShopOfferSlotUI purchasedSlot)
        {
            if (purchasedSlot.CurrentOffer?.Option != null)
                TriChoiceManager.Instance?.MarkShopChoiceSold(purchasedSlot.CurrentOffer.Option.Id);

            purchasedSlot.SetEmpty();

            foreach (var slotUI in _offerSlotUIs)
            {
                if (slotUI == null || slotUI == purchasedSlot || !slotUI.gameObject.activeSelf)
                    continue;

                // 다른 구매로 무효해진 상품(예: 엘리트 승격으로 교체된 포탑의 강화, 상한 도달)은 비우지 않고
                // 구매만 막는다 — 눈앞에서 상품이 사라지면 오동작처럼 보인다. 리롤/새 상점부터는 아예 안 뜬다.
                if (!slotUI.HasValidOffer)
                    slotUI.SetUnavailable();
                else
                    slotUI.Refresh();
            }

            _RefreshTurretSlotText();
            GameEventSystem.Publish(new ShopStateChangedEvent());
        }

        // 헤더의 포탑 칸 수 표시. 꽉 차면 색이 바뀌어, 포탑 카드가 회색인 이유를 설명한다.
        private void _RefreshTurretSlotText()
        {
            if (turretSlotText == null || TrainManager.Instance == null)
                return;

            int currentTrainCount = TrainManager.Instance.GetTrainCount();
            int maxTrainCount = TrainManager.Instance.GetMaxTrainCount();

            // 라벨은 시트에 키가 생기면 자동으로 번역된다(없으면 fallback).
            string label = LocalizeHelper.GetByKey("UI_Shop_TurretSlot", "포탑");

            turretSlotText.text = $"{label} {currentTrainCount}/{maxTrainCount}";
            turretSlotText.color = currentTrainCount >= maxTrainCount
                ? turretSlotFullColor
                : _turretSlotOriginalColor;
        }

        // 리롤: 코인을 차감하고 슬롯 전체를 다시 추첨한다. 비용은 리롤마다 역 수 비례 증가분만큼 오른다.
        private void _OnRerollButtonClick()
        {
            int spentCoin = 0;

            if (_freeRerollsLeft > 0)
            {
                // 무료 새로고침은 코인을 쓰지 않고 유료 비용도 올리지 않는다.
                _freeRerollsLeft--;
            }
            else
            {
                // 코인 부족 시엔 버튼 interactable이 이미 꺼져 있지만, 방어적으로 다시 확인한다.
                // 차감·검증 = UserDataManager 단일 경로 (상점 슬롯 구매와 동일).
                int discountedCost = _GetDiscountedRerollCost();

                if (UserDataManager.Instance == null || !UserDataManager.Instance.TrySpendCoin(discountedCost))
                    return;

                spentCoin = discountedCost;
                _currentRerollCost = offerPricing.GetNextRerollBaseCost(_currentRerollCost, _firstRerollCost);
            }

            _RebuildOfferSlots();
            _RefreshRerollUI();
            GameEventSystem.Publish(new ShopStateChangedEvent());
            AnalyticsManager.LogCustomEvent("shop_reroll", ("is_free", spentCoin == 0), ("cost", spentCoin));
        }

        private void _OnChangeCoin(ChangeCoinUIEvent changeCoinEvent)
        {
            // 코인 변경은 전투 중 처치마다 발행되는 고빈도 이벤트 — 상점이 닫혀 있으면 스킵.
            if (!isShopOpen)
                return;

            // 구독 순서에 의존하지 않도록 이벤트의 AfterCoin을 직접 기준으로 사용한다.
            _ApplyRerollUI(changeCoinEvent.AfterCoin);
        }

        // 스킬 트리 '새로고침 할인'을 적용한 지금 리롤 비용.
        private int _GetDiscountedRerollCost() => offerPricing.ApplyRerollDiscount(_currentRerollCost);

        private void _RefreshRerollUI()
        {
            _ApplyRerollUI(UserDataManager.Instance != null ? UserDataManager.Instance.Coin : 0);
        }

        // 현재 리롤 비용을 라벨에 표기한다. 코인이 부족하면 금액을 빨간색으로 표기하고 버튼을 비활성화한다.
        private void _ApplyRerollUI(int coin)
        {
            bool hasFreeReroll = _freeRerollsLeft > 0;
            int rerollCost = _GetDiscountedRerollCost();
            bool canReroll = hasFreeReroll || coin >= rerollCost;

            if (rerollLabelText != null)
            {
                int costSizePercent = Mathf.RoundToInt(rerollCostFontScale * 100f);
                int coinIconSizePercent = Mathf.RoundToInt(rerollCoinIconFontScale * 100f);

                // 라벨은 매번 조회한다. 언어를 바꾼 뒤 상점을 다시 열어도 갱신되도록.
                // 키가 없거나 초기화 전이면 프리팹 원문(_rerollLabelPrefix)으로 떨어진다.
                string rerollLabel = LocalizeHelper.GetByKey("UI_Reroll", _rerollLabelPrefix);

                // 코인 부족은 상점 카드처럼 금액만 빨갛게 — 버튼 이름까지 물들이지 않는다.
                string costText = $"{rerollCost.ToCommaString()}$";

                if (!canReroll)
                    costText = $"<color=#{ColorUtility.ToHtmlStringRGBA(rerollInsufficientColor)}>{costText}</color>";

                // 무료 횟수가 남아 있으면 비용 대신 "무료 ×N"을 보여준다.
                string costLine = hasFreeReroll
                    ? $"{LocalizeHelper.GetByKey("UI_Reroll_Free", "무료")} ×{_freeRerollsLeft}"
                    : $"<size={coinIconSizePercent}%><sprite name=\"Coin\"></size> {costText}";

                rerollLabelText.text = $"{rerollLabel}\n<size={costSizePercent}%>{costLine}</size>";
                rerollLabelText.color = _rerollLabelOriginalColor;
            }

            if (rerollButton != null)
                rerollButton.interactable = canReroll;
        }
    }
}