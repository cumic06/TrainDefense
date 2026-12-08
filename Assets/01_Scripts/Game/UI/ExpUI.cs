using UnityEngine;
using UnityEngine.UI;
using DG.Tweening;
using Cumic;
using Cumic.Events;
using TrainDefense.Game.Events;
using TMPro;
using TrainDefense.Localize;

namespace TrainDefense.Game.UI
{
    public class ExpUI : MonoBehaviour
    {
        #region Fields
        [SerializeField]
        private float tweenDuration = 0.4f;
        [SerializeField]
        private TMP_Text expText;
        [SerializeField]
        private TMP_Text levelText;
        #endregion

        private Slider _slider;

        private void Awake()
        {
            // 코드가 글자를 넣는 화면이라, 아랍어처럼 오른쪽→왼쪽 언어에서 글 방향이 맞도록 아래 글자를 맡긴다.
            LocalizeFontSwitcher.RegisterDirectionInChildren(levelText);

            _slider = GetComponent<Slider>();
        }

        private void Start()
        {
            GameEventSystem.Subscribe<AddExpEvent>(OnAddExp);
            GameEventSystem.Subscribe<LevelUpEvent>(OnLevelUp);
            GameEventSystem.Subscribe<GameEnterEvent>(OnGameEnter);
            GameEventSystem.Subscribe<RunRestoredEvent>(_OnRunRestored);

            Setup();
        }

        private void Setup()
        {
            // if (UserDataManager.Instance != null)
            // {
            //     _slider.value = UserDataManager.Instance.ExpPercent;
            // }
            // else
            // {
            _slider.value = 0;
            // }
            // 게임 진입 연출 도중 GameEnterEvent가 _currentExp/_currentLevel을 리셋하기 전이라, 시작 표시는
            // 분자 0 + 분모는 레벨 1 기준으로 고정한다. GetNextLevelUpExp()(=_currentLevel 의존)를 쓰면
            // 구독 순서에 따라 로비 시뮬레이션에서 누적된 레벨(2 이상)의 필요량(약 879)이 잠깐 보인다.
            if (expText != null && UserDataManager.Instance != null)
                expText.text = $"0 / {((int)UserDataManager.Instance.GetNextLevelUpExp(1)).ToCommaString()}";
            if (levelText != null)
                levelText.text = _FormatLevel(1);
        }

        private void OnDestroy()
        {
            GameEventSystem.Unsubscribe<AddExpEvent>(OnAddExp);
            GameEventSystem.Unsubscribe<LevelUpEvent>(OnLevelUp);
            GameEventSystem.Unsubscribe<GameEnterEvent>(OnGameEnter);
            GameEventSystem.Unsubscribe<RunRestoredEvent>(_OnRunRestored);
        }

        // 이어하기 복원 직후. 경험치는 이벤트로만 갱신되므로 복원된 값으로 게이지·텍스트를 다시 그린다.
        private void _OnRunRestored(RunRestoredEvent runRestoredEvent)
        {
            if (UserDataManager.Instance == null)
                return;

            _slider.value = UserDataManager.Instance.ExpPercent;
            UpdateExpText();

            // 복원은 LevelUpEvent 없이 레벨을 바로 바꾸므로 레벨 글자도 여기서 맞춘다.
            if (levelText != null)
                levelText.text = _FormatLevel(UserDataManager.Instance.CurrentLevel);
        }

        // 게임 진입 시 0부터 시작. UserDataManager의 _currentExp=0 리셋(OnGameEnter)이 이 콜백보다
        // 늦게 실행될 수 있어, CurrentExp를 읽으면 로비 시뮬레이션에서 누적된 값이 잠깐 표시된다.
        // 분자는 0으로 고정(Setup 재사용)해 콜백 순서와 무관하게 0부터 보이도록 한다.
        private void OnGameEnter(GameEnterEvent gameEnterEvent)
        {
            Setup();
        }

        private void OnAddExp(AddExpEvent addExpEvent)
        {
            if (UserDataManager.Instance == null) return;

            _slider.DOValue(UserDataManager.Instance.ExpPercent, tweenDuration).SetUpdate(true);
            UpdateExpText();
        }

        // 레벨 표시는 AddExpEvent가 아니라 LevelUpEvent로 갱신한다. LevelUpEvent는 UserDataManager가
        // 레벨을 올린 뒤 발행하므로 구독 순서와 무관하게 CurrentLevel이 항상 갱신 완료 상태다.
        private void OnLevelUp(LevelUpEvent levelUpEvent)
        {
            if (levelText == null || UserDataManager.Instance == null) return;

            levelText.text = _FormatLevel(UserDataManager.Instance.CurrentLevel);
        }

        // "Lv 3" 형식. 언어마다 레벨 약어가 달라(Nv/Ур./Stufe…) 키에서 서식을 받는다.
        private static string _FormatLevel(int level)
        {
            return string.Format(LocalizeHelper.GetByKey("UI_Level_Format", "Lv {0}"), level);
        }

        private void UpdateExpText()
        {
            if (expText == null || UserDataManager.Instance == null) return;

            expText.text = $"{UserDataManager.Instance.CurrentExp.ToCommaString()} / {((int)UserDataManager.Instance.GetNextLevelUpExp()).ToCommaString()}";
        }
    }
}