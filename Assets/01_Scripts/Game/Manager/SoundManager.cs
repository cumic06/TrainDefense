using Cumic;
using Cumic.Events;
using DG.Tweening;
using System.Collections.Generic;
using TrainDefense.Game.Datas;
using TrainDefense.Game.Events;
using UnityEngine;

namespace TrainDefense.Game
{
    public class SoundManager : Singleton<SoundManager>
    {
        private enum SfxDuplicatePolicy
        {
            Allow,
            RestartExisting,
            IgnoreNew,
        }

        #region Variable

        #region Fields
        [Header("Audio Sources")]
        [SerializeField]
        private AudioSource bgmSoundSource;
        [SerializeField]
        private AudioSource sfxSoundSourcePrefab;
        [SerializeField]
        private Transform sfxRoot;

        [Header("Settings")]
        [Range(0f, 1f)]
        [SerializeField]
        private float bgmVolume = 1f;
        [Range(0f, 1f)]
        [SerializeField]
        private float sfxVolume = 1f;

        [Header("SFX Behavior")]
        [SerializeField]
        private SfxDuplicatePolicy sfxDuplicatePolicy = SfxDuplicatePolicy.RestartExisting;

        [Header("BGM Muffle (GameOver)")]
        [SerializeField]
        private float muffleCutoff = 1400f;
        [SerializeField]
        private float muffleTweenDuration = 0.6f;

        public float BGMVolume => bgmVolume;
        public float SFXVolume => sfxVolume;
        #endregion

        public bool IsBgmMuted { get; private set; }
        public bool IsSfxMuted { get; private set; }

        // 옵션 Mute와 독립된 일시 억제 플래그 (삼중택일 등 UI 중 SFX 차단용)
        private bool _isSfxSuppressed = false;
        private bool IsSfxSilenced => IsSfxMuted || _isSfxSuppressed;

        private readonly Stack<AudioSource> _sfxPool = new();
        private readonly List<AudioSource> _activeSfxSources = new();
        private readonly Dictionary<AudioSource, float> _sfxBaseVolumes = new();
        // ignoreSuppress로 재생된 SFX(UI 사운드 등) — 일시 억제(Pause)에도 음소거되지 않는다.
        private readonly HashSet<AudioSource> _suppressImmuneSources = new();
        // StopSFX(fade)로 볼륨을 줄이며 꺼지는 중인 SFX. 재생 중으로 치지 않고, 같은 소리를 다시 틀면 처음부터가 아니라 볼륨만 되살린다.
        private readonly HashSet<AudioSource> _fadingOutSources = new();
        private SoundDB _soundDB;
        private float _currentBgmBaseVolume = 1f;

        private const float _normalCutoff = 22000f;
        // 같은 원샷 클립이 동시에 울릴 수 있는 수. 그 위로는 가장 오래된 소리를 다시 시작한다(RestartExisting).
        private const int MAX_ONE_SHOT_VOICES_PER_CLIP = 2;
        private AudioLowPassFilter _bgmLowPass;
        private Tween _bgmMuffleTween;

        private SoundDB _GetSoundDB()
        {
            if (_soundDB == null)
            {
                if (DatabaseManager.Instance != null && DatabaseManager.Instance.GetDB() != null)
                {
                    _soundDB = DatabaseManager.Instance.GetDB().SoundDB;
                    if (_soundDB != null)
                    {
                        _soundDB.Initialize();
                    }
                }
            }
            return _soundDB;
        }

        #endregion

        private void Start()
        {
            if (sfxSoundSourcePrefab != null)
            {
                ConfigureSfxSourceDefaults(sfxSoundSourcePrefab);
                ResetSfxSource(sfxSoundSourcePrefab);
                sfxSoundSourcePrefab.gameObject.SetActive(false);
            }

            if (sfxRoot == null || (sfxSoundSourcePrefab != null && sfxRoot == sfxSoundSourcePrefab.transform))
            {
                sfxRoot = new GameObject("SFX_Root").transform;
                sfxRoot.SetParent(transform);
                sfxRoot.localPosition = Vector3.zero;
                sfxRoot.localRotation = Quaternion.identity;
                sfxRoot.localScale = Vector3.one;
            }

            LoadOptions();
            _SubscribeEvents();
        }

        private void OnDestroy()
        {
            _UnsubscribeEvents();
        }

        #region Sub/UnSub
        private void _SubscribeEvents()
        {
            GameEventSystem.Subscribe<GameOverStartEvent>(_OnGameOverStart);
            GameEventSystem.Subscribe<GameEnterEvent>(_OnGameEnter);
        }

        private void _UnsubscribeEvents()
        {
            GameEventSystem.Unsubscribe<GameOverStartEvent>(_OnGameOverStart);
            GameEventSystem.Unsubscribe<GameEnterEvent>(_OnGameEnter);
        }

        private void _OnGameOverStart(GameOverStartEvent gameOverStartEvent)
        {
            MuffleBGM(gameOverStartEvent.Duration);
        }

        private void _OnGameEnter(GameEnterEvent gameEnterEvent)
        {
            ClearBGMMuffle();
        }
        #endregion

        private void LoadOptions()
        {
            var option = UserOptionDataParser.Load();
            bgmVolume = Mathf.Clamp01(option.BgmVolume);
            sfxVolume = Mathf.Clamp01(option.SfxVolume);
            IsBgmMuted = option.IsBgmMuted;
            IsSfxMuted = option.IsSfxMuted;

            if (bgmSoundSource != null)
            {
                bgmSoundSource.volume = _currentBgmBaseVolume * bgmVolume;
                bgmSoundSource.mute = IsBgmMuted;
            }
        }

        private void SaveOptions()
        {
            var option = (UserDataManager.Instance != null && UserDataManager.Instance.UserOptionData != null)
                ? UserDataManager.Instance.UserOptionData
                : UserOptionDataParser.Load();

            option.BgmVolume = bgmVolume;
            option.SfxVolume = sfxVolume;
            option.IsBgmMuted = IsBgmMuted;
            option.IsSfxMuted = IsSfxMuted;
            UserOptionDataParser.Save(option);
        }

        public void PlayBGMOnInit()
        {
            PlayBGM(SoundType.BGM_Lobby);
        }

        #region BGM Management

        public void PlayBGM(SoundType type)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundData(type);
            if (data != null)
                PlayBGM(data);
        }

        public void PlayBGM(string id)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundData(id);
            if (data != null)
                PlayBGM(data);
        }

        public void PlayBGMByClipId(string clipId)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundDataByClipId(clipId);
            if (data != null)
                PlayBGM(data);
        }

        public void PlayBGM(SoundData data)
        {
            if (bgmSoundSource == null)
                return;
            if (data == null || data.Clip == null)
                return;

            _currentBgmBaseVolume = data.Volume;
            bgmSoundSource.clip = data.Clip;
            bgmSoundSource.volume = _currentBgmBaseVolume * bgmVolume;
            bgmSoundSource.loop = true;
            bgmSoundSource.mute = IsBgmMuted;
            bgmSoundSource.Play();

            // 새 BGM은 항상 뭉갬 상태를 해제하고 시작 (재시도/스테이지 전환 시 복원)
            ClearBGMMuffle();
        }

        public void StopBGM()
        {
            if (bgmSoundSource != null)
            {
                bgmSoundSource.Stop();
            }
        }

        public void PauseBGM()
        {
            if (bgmSoundSource != null)
            {
                bgmSoundSource.Pause();
            }
        }

        public void ResumeBGM()
        {
            if (bgmSoundSource != null)
            {
                bgmSoundSource.UnPause();
            }
        }

        public void SetBGMVolume(float volume)
        {
            bgmVolume = Mathf.Clamp01(volume);
            if (bgmSoundSource != null)
            {
                bgmSoundSource.volume = _currentBgmBaseVolume * bgmVolume;
            }
            SaveOptions();
        }

        public void MuteBGM(bool mute)
        {
            IsBgmMuted = mute;
            if (bgmSoundSource != null)
            {
                bgmSoundSource.mute = IsBgmMuted;
            }
            SaveOptions();
        }

        public void MuteBGM()
        {
            IsBgmMuted = !IsBgmMuted;
            if (bgmSoundSource != null)
            {
                bgmSoundSource.mute = IsBgmMuted;
            }
            SaveOptions();
        }

        // GameOver 등에서 BGM을 LowPass로 먹먹하게(뭉개지게) 만든다. cutoff를 낮출수록 더 뭉개짐.
        public void MuffleBGM(float duration)
        {
            if (bgmSoundSource == null)
                return;

            var lowPass = _EnsureBgmLowPass();
            if (lowPass == null)
                return;

            _bgmMuffleTween?.Kill();

            float tweenDuration = duration > 0f ? duration : muffleTweenDuration;
            _bgmMuffleTween = DOTween.To(() => lowPass.cutoffFrequency, x => lowPass.cutoffFrequency = x, muffleCutoff, tweenDuration)
                .SetEase(Ease.OutCubic)
                .SetUpdate(true);
        }

        // BGM 뭉갬 상태 해제 (cutoff를 전대역으로 복원). duration<=0이면 즉시.
        public void ClearBGMMuffle(float duration = 0f)
        {
            _bgmMuffleTween?.Kill();

            if (_bgmLowPass == null)
                return;

            if (duration <= 0f)
            {
                _bgmLowPass.cutoffFrequency = _normalCutoff;

                return;
            }

            _bgmMuffleTween = DOTween.To(() => _bgmLowPass.cutoffFrequency, x => _bgmLowPass.cutoffFrequency = x, _normalCutoff, duration)
                .SetEase(Ease.OutCubic)
                .SetUpdate(true);
        }

        private AudioLowPassFilter _EnsureBgmLowPass()
        {
            if (_bgmLowPass == null && bgmSoundSource != null)
            {
                _bgmLowPass = bgmSoundSource.GetComponent<AudioLowPassFilter>();
                if (_bgmLowPass == null)
                    _bgmLowPass = bgmSoundSource.gameObject.AddComponent<AudioLowPassFilter>();

                // 부착 직후 기본 cutoff(약 5kHz)로 인해 미리 뭉개지지 않도록 전대역으로 초기화
                _bgmLowPass.cutoffFrequency = _normalCutoff;
            }

            return _bgmLowPass;
        }

        #endregion

        #region SFX Management

        public void PlaySFX(SoundType type, bool isLoop = false, bool ignoreSuppress = false)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundData(type);
            if (data != null)
                PlaySFX(data, isLoop, ignoreSuppress);
        }

        public void PlaySFX(string id, bool isLoop = false)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundData(id);
            if (data != null)
                PlaySFX(data, isLoop);
        }

        public void PlaySFXByClipId(string clipId, bool isLoop = false)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundDataByClipId(clipId);
            if (data != null)
                PlaySFX(data, isLoop);
        }

        public void PlaySFX(SoundData data, bool isLoop, bool ignoreSuppress = false)
        {
            if (data == null || data.Clip == null)
                return;

            // 옵션 음소거는 항상 존중하되, 일시 억제(Pause 등)는 ignoreSuppress로 우회 가능
            bool silenced = IsSfxMuted || (_isSfxSuppressed && !ignoreSuppress);
            // 원샷은 버리지만 반복음은 소리만 끈 채 돌린다. 반복음은 켠 쪽(화염 포탑·범위 포탑·블랙홀)이 "켜져 있다"고 기억하고
            // 다시 부르지 않으므로, 여기서 버리면 음소거를 풀어도 껐다 다시 켤 때까지(화염은 표적을 잃을 때까지) 소리가 없다.
            // 소스의 mute는 ApplySfxSettings가 걸고 MuteSFX·SuppressSFX가 풀 때 함께 풀린다.
            if (silenced && !isLoop)
                return;

            // 루프는 StopSFX·IsSFXPlaying이 클립으로 소스를 찾으므로 항상 하나만 둔다.
            // 원샷은 MAX_ONE_SHOT_VOICES_PER_CLIP개까지 겹쳐 울리고 그 위로만 가장 오래된 것을 다시 시작한다
            // (박격포 발사음을 포탑 여러 대와 플레이어 포격이 같이 쓰면서 서로 끊던 문제).
            var existing = FindOldestActiveSfxSourceByClip(data.Clip, out int voiceCount);
            if (existing != null)
            {
                // 페이드아웃으로 꺼지던 소리를 다시 잡으면 중복 정책과 무관하게 처음부터 틀지 않고 볼륨만 되살려 이어 간다.
                if (_fadingOutSources.Contains(existing))
                {
                    existing.DOKill();
                    _fadingOutSources.Remove(existing);
                    ApplySfxSettings(existing, data, ignoreSuppress);
                    existing.loop = isLoop;
                    return;
                }

                if (sfxDuplicatePolicy == SfxDuplicatePolicy.IgnoreNew)
                    return;

                if (sfxDuplicatePolicy == SfxDuplicatePolicy.RestartExisting && (isLoop || voiceCount >= MAX_ONE_SHOT_VOICES_PER_CLIP))
                {
                    // ApplySfxSettings → ConfigureSfxSourceDefaults가 loop=false로 덮어쓰므로
                    // 재생 직전에 loop 플래그를 복원해야 한다. 누락 시 루프 SFX(냉기포탑 등)가
                    // one-shot으로 변질되어 재생 종료 후 풀 반환→영구 무음 버그 발생.
                    ApplySfxSettings(existing, data, ignoreSuppress);
                    existing.loop = isLoop;
                    existing.Stop();
                    existing.Play();
                    return;
                }
            }

            AudioSource source = GetSfxSource();
            ApplySfxSettings(source, data, ignoreSuppress);
            source.loop = isLoop;
            source.Play();

            _activeSfxSources.Add(source);
        }

        public void StopSFX(SoundType type)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundData(type);
            if (data != null)
                StopSFX(data);
        }

        public void StopSFX(SoundData data)
        {
            StopSFX(data, 0f);
        }

        public void StopSFX(SoundType type, float fadeSeconds)
        {
            var db = _GetSoundDB();
            if (db == null)
                return;
            var data = db.GetSoundData(type);
            if (data != null)
                StopSFX(data, fadeSeconds);
        }

        // fadeSeconds 동안 볼륨을 0까지 내린 뒤 멈춘다. 상점·일시정지(timeScale 0) 중에도 끝까지 내려가게 unscaled로 돈다.
        public void StopSFX(SoundData data, float fadeSeconds)
        {
            if (data == null || data.Clip == null)
                return;

            var existing = FindActiveSfxSourceByClip(data.Clip);
            if (existing == null)
                return;

            if (fadeSeconds <= 0f)
            {
                existing.Stop();
                return;
            }

            existing.DOKill();
            _fadingOutSources.Add(existing);
            // 기본 곡선(OutQuad)은 절반 지점에 이미 -12dB라 짧은 페이드가 뚝 끊기는 것처럼 들린다. 직선으로 고르게 줄인다.
            existing.DOFade(0f, fadeSeconds).SetEase(Ease.Linear).SetUpdate(true).OnComplete(() =>
            {
                _fadingOutSources.Remove(existing);
                existing.Stop();
            });
        }

        public bool IsSFXPlaying(SoundType type)
        {
            var db = _GetSoundDB();
            if (db == null)
                return false;

            var data = db.GetSoundData(type);
            var existing = data != null ? FindActiveSfxSourceByClip(data.Clip) : null;

            // 페이드아웃으로 꺼지는 중인 소리는 재생 중으로 치지 않는다 — 다시 잡는 쪽이 PlaySFX를 불러 이어 가게.
            return existing != null && !_fadingOutSources.Contains(existing);
        }

        private void ApplySfxSettings(AudioSource source, SoundData data, bool ignoreSuppress = false)
        {
            ConfigureSfxSourceDefaults(source);
            source.clip = data.Clip;
            // UI 사운드(ignoreSuppress)는 일시정지(AudioListener.pause)와 SFX 일시 억제를 모두 무시한다.
            source.ignoreListenerPause = ignoreSuppress;
            if (ignoreSuppress)
                _suppressImmuneSources.Add(source);
            else
                _suppressImmuneSources.Remove(source);
            _sfxBaseVolumes[source] = data.Volume;
            source.volume = data.Volume * sfxVolume;
            source.mute = ignoreSuppress ? IsSfxMuted : IsSfxSilenced;
        }

        private AudioSource FindActiveSfxSourceByClip(AudioClip clip)
        {
            if (clip == null)
                return null;

            for (int i = _activeSfxSources.Count - 1; i >= 0; i--)
            {
                var source = _activeSfxSources[i];
                if (source == null)
                {
                    _activeSfxSources.RemoveAt(i);
                    continue;
                }

                if (source.isPlaying && source.clip == clip)
                    return source;
            }

            return null;
        }

        // 같은 클립을 재생 중인 소스 수를 세고, 그중 재생이 가장 많이 진행된(곧 끝날) 소스를 돌려준다. 겹침 상한에 걸리면 이것을 다시 시작한다.
        private AudioSource FindOldestActiveSfxSourceByClip(AudioClip clip, out int voiceCount)
        {
            voiceCount = 0;
            if (clip == null)
                return null;

            AudioSource oldest = null;
            for (int i = _activeSfxSources.Count - 1; i >= 0; i--)
            {
                var source = _activeSfxSources[i];
                if (source == null)
                {
                    _activeSfxSources.RemoveAt(i);
                    continue;
                }

                if (!source.isPlaying || source.clip != clip)
                    continue;

                voiceCount++;
                if (oldest == null || source.time > oldest.time)
                    oldest = source;
            }

            return oldest;
        }

        private AudioSource GetSfxSource()
        {
            AudioSource source;
            if (_sfxPool.Count > 0)
            {
                source = _sfxPool.Pop();
            }
            else
            {
                source = CreateSfxSource();
            }

            ResetSfxSource(source);
            ConfigureSfxSourceDefaults(source);
            source.gameObject.SetActive(true);

            return source;
        }

        private AudioSource CreateSfxSource()
        {
            AudioSource source;
            if (sfxSoundSourcePrefab != null)
            {
                source = Instantiate(sfxSoundSourcePrefab, sfxRoot);
            }
            else
            {
                GameObject go = new GameObject("SFXSource");
                go.transform.SetParent(sfxRoot);
                source = go.AddComponent<AudioSource>();
            }

            ConfigureSfxSourceDefaults(source);
            return source;
        }

        public void SetSFXVolume(float volume)
        {
            var previous = sfxVolume;
            sfxVolume = Mathf.Clamp01(volume);

            if (Mathf.Approximately(previous, sfxVolume))
            {
                SaveOptions();
                return;
            }

            foreach (var source in _activeSfxSources)
            {
                if (source == null)
                    continue;

                var baseVolume = _sfxBaseVolumes.TryGetValue(source, out var v) ? v : 1f;
                source.volume = baseVolume * sfxVolume;
            }

            foreach (var source in _sfxPool)
            {
                if (source == null)
                    continue;
                var baseVolume = _sfxBaseVolumes.TryGetValue(source, out var v) ? v : 1f;
                source.volume = baseVolume * sfxVolume;
            }

            SaveOptions();
        }

        public void MuteSFX(bool mute)
        {
            IsSfxMuted = mute;
            foreach (var source in _activeSfxSources)
            {
                if (source == null)
                    continue;
                source.mute = _suppressImmuneSources.Contains(source) ? IsSfxMuted : IsSfxSilenced;
            }
            SaveOptions();
        }

        public void MuteSFX()
        {
            IsSfxMuted = !IsSfxMuted;
            foreach (var source in _activeSfxSources)
            {
                if (source == null)
                    continue;
                source.mute = _suppressImmuneSources.Contains(source) ? IsSfxMuted : IsSfxSilenced;
            }
            SaveOptions();
        }

        // 옵션 Mute 상태와 무관하게 일시적으로 SFX를 차단/복원한다.
        // 옵션값을 덮어쓰지 않으므로 저장되지 않는다.
        public void SuppressSFX(bool suppress)
        {
            _isSfxSuppressed = suppress;
            foreach (var source in _activeSfxSources)
            {
                if (source == null)
                    continue;
                // 억제 면제(UI 사운드)는 옵션 음소거만 따른다.
                source.mute = _suppressImmuneSources.Contains(source) ? IsSfxMuted : IsSfxSilenced;
            }
        }

        private void Update()
        {
            // 재생이 끝난 SFX Source들을 풀로 반환
            for (int i = _activeSfxSources.Count - 1; i >= 0; i--)
            {
                var source = _activeSfxSources[i];
                if (source == null)
                {
                    _activeSfxSources.RemoveAt(i);
                    continue;
                }

                if (!source.isPlaying)
                {
                    ReturnSfxSource(source);
                    _activeSfxSources.RemoveAt(i);
                }
            }
        }

        private void ReturnSfxSource(AudioSource source)
        {
            if (source == null)
                return;

            // 페이드아웃 도중 풀로 돌아가면(StopAllSFX 등) 트윈이 남아 재사용된 소스를 끄지 않게 먼저 죽인다.
            source.DOKill();
            _fadingOutSources.Remove(source);
            ResetSfxSource(source);
            ConfigureSfxSourceDefaults(source);
            source.gameObject.SetActive(false);
            _sfxPool.Push(source);
            _sfxBaseVolumes[source] = 1f;
            _suppressImmuneSources.Remove(source);
        }

        private void ConfigureSfxSourceDefaults(AudioSource source)
        {
            if (source == null)
                return;

            source.playOnAwake = false;
            source.loop = false;
            source.ignoreListenerPause = false;
            source.mute = IsSfxSilenced;
        }

        private void ResetSfxSource(AudioSource source)
        {
            if (source == null)
                return;

            if (source.isPlaying || source.clip != null)
            {
                source.Stop();
            }

            if (source.clip != null)
            {
                source.time = 0f;
                source.clip = null;
            }
        }

        public void StopAllSFX()
        {
            foreach (var source in _activeSfxSources)
            {
                // 씬 언로드 중 소스 오브젝트가 먼저 파괴됐을 수 있다. 하나가 죽었다고 나머지 정리를 건너뛰지 않는다.
                if (source == null)
                    continue;

                source.Stop();
                ReturnSfxSource(source);
            }
            _activeSfxSources.Clear();
        }

        #endregion
    }
}
