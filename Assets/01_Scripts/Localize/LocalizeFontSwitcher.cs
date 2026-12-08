using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace TrainDefense.Localize
{
    public class LocalizeFontSwitcher : MonoBehaviour
    {
        #region Fields
        #endregion

        #region Variables
        private static LocalizeFontSwitcher _instance;
        private readonly List<(TextMeshProUGUI tmp, TMP_FontAsset originalFont, Material originalMaterial, FontStyles originalFontStyle, bool isDirectionOnly)> _registered = new();
        #endregion

        #region LifeCycle
        private void OnEnable()
        {
            _SubscribeEvents();
        }

        private void OnDisable()
        {
            _UnsubscribeEvents();
        }

        private void Awake()
        {
            if (_instance != null)
            {
                Destroy(gameObject);

                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);
        }
        #endregion

        #region Sub/UnSub
        private void _SubscribeEvents()
        {
            Localization.OnLanguageChanged += _ApplyAll;
            Localization.OnInitialized += _ApplyAll;
            if (Localization.IsInitialized) _ApplyAll();
        }

        private void _UnsubscribeEvents()
        {
            Localization.OnLanguageChanged -= _ApplyAll;
            Localization.OnInitialized -= _ApplyAll;
        }
        #endregion

        public static void Register(TextMeshProUGUI tmp)
        {
            if (_instance == null || tmp == null) return;

            _instance._registered.Add((tmp, tmp.font, tmp.fontSharedMaterial, tmp.fontStyle, false));
            _instance._ApplySingle(tmp, tmp.font, tmp.fontSharedMaterial, tmp.fontStyle, false);
        }

        // 글꼴은 그대로 두고 글 방향만 언어에 맞춘다. 코드가 글자를 넣는 화면(업적·도감·옵션 등)이 자기 아래 글자를 한 번에 맡긴다.
        // LocalizeText·LocalizeFontTarget이 붙은 글자는 그쪽이 맡고, 이미 등록된 글자는 다시 넣지 않는다.
        public static void RegisterDirectionInChildren(Component root)
        {
            if (_instance == null || root == null) return;

            // 닫힌 창의 글자가 쌓이지 않게, 새로 맡을 때마다 사라진 글자를 먼저 걷어 낸다.
            _instance._registered.RemoveAll(registeredEntry => registeredEntry.tmp == null);

            foreach (TextMeshProUGUI childText in root.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                if (childText.GetComponent<LocalizeText>() != null || childText.GetComponent<LocalizeFontTarget>() != null) continue;
                if (_instance._registered.Exists(registeredEntry => registeredEntry.tmp == childText)) continue;

                _instance._registered.Add((childText, childText.font, childText.fontSharedMaterial, childText.fontStyle, true));
                _instance._ApplySingle(childText, childText.font, childText.fontSharedMaterial, childText.fontStyle, true);
            }
        }

        public static void Unregister(TextMeshProUGUI tmp)
        {
            if (_instance == null) return;

            _instance._registered.RemoveAll(x => x.tmp == tmp);
        }

        private void _ApplyAll()
        {
            for (int i = _registered.Count - 1; i >= 0; i--)
            {
                var (tmp, originalFont, originalMaterial, originalFontStyle, isDirectionOnly) = _registered[i];

                if (tmp == null)
                {
                    _registered.RemoveAt(i);

                    continue;
                }

                _ApplySingle(tmp, originalFont, originalMaterial, originalFontStyle, isDirectionOnly);
            }
        }

        private void _ApplySingle(TextMeshProUGUI tmp, TMP_FontAsset originalFont, Material originalMaterial, FontStyles originalFontStyle, bool isDirectionOnly)
        {
            var setting = Localization.Setting;
            if (setting == null) return;

            string code = Localization.CurrentLanguageCode;
            if (isDirectionOnly)
            {
                RightToLeftTextPreprocessor.ApplyDirection(tmp, Localization.IsRightToLeft(code));

                return;
            }

            // 언어코드별 폰트 테이블 조회. 지정 폰트가 없으면 원래 폰트 유지.
            var font = setting.GetFont(code);
            bool useCustom = font != null;

            tmp.font = useCustom ? font : originalFont;
            tmp.fontSharedMaterial = useCustom ? font.material : originalMaterial;
            // 일본어는 기존처럼 Bold 가미(가독성). 그 외 언어는 원래 스타일 유지.
            bool isJapanese = code == "Japanese";
            tmp.fontStyle = isJapanese ? (originalFontStyle | FontStyles.Bold) : originalFontStyle;
            // RTL(아랍어/히브리어 등) 언어면 텍스트 방향을 오른쪽→왼쪽으로 맞추고 전처리기를 붙인다.
            RightToLeftTextPreprocessor.ApplyDirection(tmp, Localization.IsRightToLeft(code));
        }
    }
}
