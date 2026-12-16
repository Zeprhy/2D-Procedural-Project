# Plan: Refactor Arsitektur Procedural Locomotion (Fase A–D)

Tanggal: 2026-12-16  
Status: **Draft desain (belum implementasi)**  
Scope: `PlatformerMovement.cs`, `ProceduralBipedLeg2DRebuild.cs`, `PelvisController2DRebuild.cs` + dependency langsung yang memakai API-nya.

> Dokumen ini memisahkan **Fakta (dari kode saat ini)** dan **Rekomendasi desain target**. Tidak ada script gameplay yang diubah.

---

## 1) Fakta (dari kode saat ini)

### 1.1 Komponen & dependency langsung
- `PlatformerMovement.cs` (`RequireComponent<Rigidbody2D>`)
  - Input: `Player_Input` (`InputX`), `Input.GetButtonDown("Jump")` di `Update()`, `Input.GetButton("Jump")` di `FixedUpdate()`.
  - Fisika: accel/decel/reversal, micro-recoil (`_recoilVelocityX`), jump, fall/low-jump gravity multiplier, stair climb (`HandleStepClimb/ApplyStepClimb/CancelStepClimb`), ground check `Physics2D.OverlapCircle` + grace timer.
  - Tidak ada slope tangent projection; tidak ada ground normal sampling.
- `ProceduralBipedLeg2DRebuild.cs`
  - Mengelola 2 IK target (`_leftTarget/_rightTarget`), home, hip.
  - State: `Idle/Walking/Airborne/Landing` (public enum `LocomotionState`).
  - Ground sampling: raycast per kaki (`SampleFootGround`) dengan filter slope angle.
  - Gait: satu kaki swing (`ActiveLeg` internal), flag `_leftStepArmed/_rightStepArmed`, `_lastSteppedLeft`, `_stepRetryTimer`, `_stepCooldownTimer`, emergency drag/rearm.
  - Swing: `SmoothStep` + `Mathf.Sin` arc; special case naik tangga (`elevationDelta > 0.06f`).
  - Idle: settle+lerp saat diam; **hard-snap** ke target saat sliding (`abs(vx) > _walkExitSpeed`).
  - Event: `OnFootstep(FootSide, Vector3)`.
- `PelvisController2DRebuild.cs`
  - `LateUpdate()` membaca movement + leg.
  - Posisi Y: bob sinus berbasis `WalkCycleNormalized` + breathing + landing dip, ditambahkan ke `_initialLocalPosition.y` (top-down, tidak berbasis tinggi foot support).
  - Rotasi: forward lean + inertia tilt + slope tilt (`TryGetAverageGroundNormal`).
  - Grounding: `GetIsGrounded()` untuk bob; `GetEffectiveGrounded()` (movement grounded ATAU `leg.HasFootGroundSupport`) untuk landing/tilt.

### 1.2 Kontrak publik / dependency eksternal (harus dipertahankan)
- `Player_Animator.cs` memakai `PlatformerMovement`:
  - properti/field: `PlayerRigidbody` (baca `linearVelocity.x`), `Freeze` (get/set), `IsGrounded` (get).
- `CameraFollow2D.cs` memakai `PlatformerMovement`:
  - `IsGrounded` (get), dan membaca `Rigidbody2D.linearVelocity` via target.
- `ProceduralBipedLeg2DRebuild` public API yang ada saat ini:
  - `event Action<FootSide, Vector3> OnFootstep`
  - `enum LocomotionState { Idle, Walking, Airborne, Landing }`
  - `enum FootSide { Left, Right }`
  - `LocomotionState CurrentState { get; }`
  - `float WalkCycleNormalized { get; }`
  - `bool HasFootGroundSupport { get; }`
  - `Vector3 LeftFootPosition { get; }`
  - `Vector3 RightFootPosition { get; }`
  - `bool TryGetAverageGroundNormal(out Vector2 normal)`
- `PlatformerMovement` public API yang ada saat ini:
  - `Rigidbody2D PlayerRigidbody { get; set; }`
  - `float Speed { get; set; }`
  - `bool Freeze { get; set; }`
  - `bool IsGrounded { get; }`
  - `bool IsMoving { get; }`
  - `bool IsMovingOrSliding { get; }`
  - `float MoveInputDirection { get; }`
  - `void ApplyMicroRecoil(float recoilForce, float hitDirectionX)`
- `ProceduralUpperBodyAim2D.cs` dan `ProceduralArm2DRebuild.cs` (dependency langsung di folder procedural) **tidak bergantung** pada movement/leg/pelvis; tidak ada field/event locomotion yang mereka konsumsi.

### 1.3 Masalah teknis yang terkonfirmasi
- Pelvis bob top-down (tidak bottom-up terhadap foot support).
- Foot arc simetris (sinus) -> feel floaty.
- Foot sliding/stick-slip saat idle sliding (hard-snap ke sample yang bergerak) dan planted foot tidak di-stick per X world.
- Trigger langkah banyak flag/patch; reversal/mundur masih rentan.
- Movement tidak slope-tangent projection; stair climb memaksa Y velocity.
- Low-jump membaca input di `FixedUpdate()` (risiko inkonsistensi), jump press sudah di `Update()`.
- Query fisika masih single-call (`Raycast`/`OverlapCircle`) tanpa `ContactFilter2D`/buffer NonAlloc (bukan bukti GC spike, tapi hygiene/consistency perlu).

---

## 2) Desain Target (Rekomendasi)

### 2.1 Prinsip desain
- Pertahankan 3 komponen existing (tanpa interface/abstraction baru yang tidak perlu).
- Satu sumber kebenaran per domain: **Movement = physics/contact**, **Leg = gait/foot placement**, **Pelvis = body pose**.
- Jangan hapus fitur existing sebelum pengganti tervalidasi (fitur dipertahankan lewat adapter/perilaku setara).
- Semua query fisika locomotion memakai `ContactFilter2D` + buffer pre-allocated (NonAlloc) untuk konsistensi; optimasi nyata berasal dari pengurangan frekuensi sampling/logika.

### 2.2 Tanggung jawab komponen (target)

#### A. `PlatformerMovement` (Physics & Contact Owner)
**Tanggung jawab:**
- Mengelola input locomotion (cache press/hold di `Update`, konsumsi di `FixedUpdate`).
- Menghasilkan velocity horizontal/vertical yang stabil (accel/decel/reversal, recoil decay, jump/fall).
- Menentukan status kontak tanah/slope/stair secara fisik.
- Menyediakan snapshot kontak untuk consumer animasi (grounded, ground normal, slope angle, mode climb).

**Bukan tanggung jawab:**
- Tidak menggerakkan IK target kaki.
- Tidak mengatur pelvis bob/tilt.
- Tidak melakukan raycast foot placement per kaki.

**Output kontrak (dipertahankan + boleh tambah properti non-breaking):**
- Existing: `IsGrounded`, `IsMoving`, `IsMovingOrSliding`, `MoveInputDirection`, `PlayerRigidbody`, `Speed`, `Freeze`, `ApplyMicroRecoil`.
- Rekomendasi tambahan (opsional, additive): `IsOnWalkableSlope`, `GroundNormal`, `IsClimbingStep` (read-only) untuk debug/consumer masa depan; tidak wajib dipakai script lain.

#### B. `ProceduralBipedLeg2DRebuild` (Gait & Foot Solver Owner)
**Tanggung jawab:**
- Menentukan gait state (`Idle/Walking/Airborne/Landing`) berdasarkan movement + support kaki.
- Mengelola state per kaki (`Planted` / `Swing`) dan transisi step.
- Menempatkan foot target (IK) dengan aturan:
  - planted: stick X world + project Y ke ground.
  - swing: lintasan Bézier + easing snappy, target valid, clamp reach.
- Menyediakan data support untuk pelvis (posisi foot planted, normal rata-rata, support validity).
- Emit `OnFootstep` saat foot landing tervalidasi.

**Bukan tanggung jawab:**
- Tidak mengubah Rigidbody/velocity.
- Tidak memutuskan jump/gravity.
- Tidak mengubah rotasi/posisi pelvis.

#### C. `PelvisController2DRebuild` (Body Pose Owner)
**Tanggung jawab:**
- Menghitung target posisi/rotasi pelvis secara bottom-up.
- Menggabungkan base support height (dari foot support) dengan offset aditif: bob, breathing, landing dip, inertia, slope tilt.
- Smoothing pose (dengan batas) tanpa mempengaruhi fisika.

**Bukan tanggung jawab:**
- Tidak melakukan ground check fisika.
- Tidak memicu footstep/gait.

---

## 3) Alur Data Target (Movement -> Leg -> Pelvis)

### 3.1 Urutan eksekusi (wajib eksplisit)
- `FixedUpdate` (physics): `PlatformerMovement`
- `Update`: `ProceduralBipedLeg2DRebuild` (sampling + gait + step progress)
- `LateUpdate`: `ProceduralBipedLeg2DRebuild` apply target transform (tetap seperti sekarang) **atau** pastikan selesai sebelum pelvis
- `LateUpdate`: `PelvisController2DRebuild` membaca hasil foot/leg

**Rekomendasi `[DefaultExecutionOrder]`:**
- `PlatformerMovement`: tidak wajib (FixedUpdate), bisa default / 0.
- `ProceduralBipedLeg2DRebuild`: `50`
- `PelvisController2DRebuild`: `100`

Ini menjaga pelvis selalu memakai foot pose frame yang sama.

### 3.2 Kontrak data antar komponen

#### Movement -> Leg (read-only)
- `IsGrounded` (fisik)
- `IsMoving`, `IsMovingOrSliding` (intent/gerak)
- `MoveInputDirection` (intent arah; utama untuk trigger step)
- `PlayerRigidbody.linearVelocity` (fallback magnitude/arah)
- (opsional additive) `IsClimbingStep`, `GroundNormal`

#### Leg -> Pelvis (read-only)
- `LeftFootPosition`, `RightFootPosition`
- `CurrentState`
- `WalkCycleNormalized` (dipertahankan; makna bisa dihaluskan)
- `HasFootGroundSupport`
- `TryGetAverageGroundNormal(out Vector2 normal)`
- (rekomendasi additive, non-breaking) `IsLeftSwinging`, `IsRightSwinging`, `GetSupportFootPose()`/properti support Y jika dibutuhkan internal; jika ditambah, harus read-only.

#### Movement -> Pelvis
- `IsGrounded` / support-aware query untuk stabilitas tilt/landing
- `PlayerRigidbody.linearVelocity`, `Speed`

### 3.3 Diagram alur (sederhana)
`Player_Input + Rigidbody2D` -> `PlatformerMovement` (physics/contact snapshot) -> `ProceduralBipedLeg2DRebuild` (foot sampling/gait/IK targets) -> `PelvisController2DRebuild` (bottom-up pelvis pose) -> Animator/Camera/Weapon tetap membaca API movement/leg yang sama.

---

## 4) State Gait & Definisi Planted/Swing (Target)

### 4.1 Gait state (public enum dipertahankan)
`LocomotionState` tetap: `Idle`, `Walking`, `Airborne`, `Landing`.

**Definisi target:**
- `Idle`: grounded/support valid, tidak ada demand langkah signifikan, kedua kaki planted/stick (boleh micro-adjust).
- `Walking`: grounded/support valid dan ada demand locomotion (input/velocity) atau swing aktif.
- `Airborne`: tidak grounded secara fisik dan support kaki tidak valid / falling fast melewati ambang.
- `Landing`: transisi sesaat setelah airborne -> grounded/support valid sampai foot contact stabil; memicu landing settle (tanpa teleport besar).

### 4.2 Foot state (per kaki, internal)
Gunakan model sederhana (tanpa state machine class baru):
- `Planted`: kaki menumpu. X world dikunci (stick), Y/rotasi diproyeksikan ke ground di X terkunci.
- `Swing`: kaki sedang melangkah dari `start` ke `target` mengikuti kurva.

**Aturan inti:**
- Maksimal 1 kaki swing pada satu waktu (default gait 2-kaki).
- Kaki planted tidak boleh di-snap ke home hanya karena body bergerak; hanya re-project / re-step saat kondisi tertentu.
- Swing selesai hanya jika target valid dan progress selesai; saat selesai -> `Planted`, emit footstep.

### 4.3 Trigger langkah (sederhana, anti-deadlock)
**Input arah (intent):**
- Primary: `MoveInputDirection` dari Movement (`-1/0/1`).
- Fallback: sign velocity X jika input 0 tapi masih bergerak (untuk slide/decay).
- Fallback akhir: facing direction.

**Pemilihan kaki langkah (tanpa banyak flag):**
- Hitung "lag score" tiap kaki relatif ke hip/home stance di sepanjang arah intent (kaki yang lebih tertinggal = skor lebih besar).
- Kandidat valid: kaki planted, tidak sedang swing, cooldown kecil selesai, jarak lag > threshold stride.
- Pilih kaki dengan lag terbesar; jika seri gunakan alternasi (`lastSteppedSide`) sebagai tie-breaker.
- Tetap simpan guard minimal: `activeSwingLeg`, `lastSteppedLeft/Side`, `stepCooldownTimer`, `lastValidGround`/retry kecil internal (boleh 1 timer), bukan banyak flag rearm darurat.

### 4.4 Definisi planted/swing yang dipakai pelvis (support)
- Jika left swing dan right planted -> support = right foot.
- Jika right swing dan left planted -> support = left foot.
- Jika keduanya planted -> support = average left/right (atau blend berbobot).
- Jika airborne/tidak valid -> fallback ke pose saat ini / home-relative offset (tanpa snap keras).

---

## 5) Interaksi Slope Detection, Stair Climbing, Foot Support (tanpa konflik)

### 5.1 Sumber data kontak (target)
**Movement (physics contact):**
- Ground check utama tetap ada (OverlapCircle atau cast setara) + grace time, tapi dievaluasi dengan data normal.
- Tambah probe normal (raycast/cast pendek ke bawah dari ground check area) untuk:
  - `groundNormal`
  - `slopeAngle`
  - klasifikasi walkable vs steep

**Leg (foot contact):**
- Raycast per kaki untuk foot placement/projection (existing) dengan `ContactFilter2D` + buffer.
- Hasil foot sample dipakai untuk IK dan support pelvis, bukan untuk memaksa Rigidbody.

### 5.2 Klasifikasi permukaan (aturan)
- `WalkableSlope`: `slopeAngle <= maxSlopeAngle` (movement & leg konsisten, default 45).
- `Steep/Riser`: normal menghadap samping (sudut terhadap up besar; untuk stair riser ~90).
- `Invalid`: di luar layer/mask atau sample tidak stabil.

### 5.3 Prioritas resolusi ( Movement )
Urutan per FixedUpdate (rekomendasi):
1. **Baca input cache** (jumpPressed/jumpHeld dari Update).
2. **Hitung desired horizontal velocity** (accel/decel/reversal + recoil).
3. **Deteksi ground contact + ground normal** (sebelum/sekitar resolve step; konsisten dengan Rigidbody).
4. **Stair assist check (mode khusus)**
   - Aktif hanya jika: grounded/support dekat tanah, ada input gerak horizontal, terdeteksi riser valid di depan (lower hit ada, upper hit kosong, face angle riser), dan tread valid ditemukan.
   - Jika climb aktif: gunakan mode climb (vertical climb speed terkontrol), batasi horizontal seperlunya, *skip slope tangent projection normal*.
5. **Slope tangent projection** (jika tidak climbing)
   - Jika grounded pada walkable slope: project horizontal speed ke tangent `tangent = (groundNormal.y, -groundNormal.x) * sign`.
   - Gunakan ini untuk mencegah jitter/bounce; sesuaikan gravity multiplier agar tidak melawan slope movement.
6. **Airborne gravity/jump**
   - Terapkan fall/low-jump multiplier hanya saat airborne / tidak menempel slope sesuai aturan.
7. **Apply final velocity** sekali per tick (minimalkan overwrite bertabrakan).

### 5.4 Aturan anti-konflik slope vs stair
- **Stair climb menang** hanya saat riser terdeteksi valid dan climb state aktif.
- **Slope projection menang** saat permukaan walkable dan bukan riser.
- Saat transisi climb selesai: satu frame/tick "settle" (clear climb state) lalu kembali ke slope/ground normal flow.
- Jangan set `velocity.y = 0` keras saat climb selesai kecuali benar-benar grounded stabil; prefer pertahankan velocity hasil physics/contact.

### 5.5 Foot support vs physics contact
- Movement `IsGrounded` = status fisika untuk kontrol (jump/coyote/gravity).
- Leg `HasFootGroundSupport` = status support animasi (anti flicker visual) berbasis sample kaki + ambang jatuh.
- Pelvis memakai **effective support** untuk pose (menghindari jitter visual), tetapi tidak boleh mengubah keputusan jump fisika.
- Jika movement airborne tapi foot support masih valid sesaat (tepi slope), leg boleh masuk Landing/Idle visual hanya dengan syarat aman (tidak memicu jump logic).

---

## 6) Field/Event/Public API yang Harus Dipertahankan

### 6.1 `PlatformerMovement` (wajib tetap)
- **Public properties/methods:**
  - `Rigidbody2D PlayerRigidbody { get; set; }`
  - `float Speed { get; set; }`
  - `bool Freeze { get; set; }`
  - `bool IsGrounded { get; }`
  - `bool IsMoving { get; }`
  - `bool IsMovingOrSliding { get; }`
  - `float MoveInputDirection { get; }`
  - `void ApplyMicroRecoil(float recoilForce, float hitDirectionX)`
- **Perilaku yang dipakai eksternal:** `Player_Animator` set/get `Freeze`, baca `PlayerRigidbody.linearVelocity.x`, baca `IsGrounded`; `CameraFollow2D` baca `IsGrounded`.

### 6.2 `ProceduralBipedLeg2DRebuild` (wajib tetap)
- **Public enums:** `LocomotionState`, `FootSide` (nama & nilai tetap).
- **Public event:** `OnFootstep` (signature tetap `Action<FootSide, Vector3>`).
- **Public properties/methods:**
  - `LocomotionState CurrentState { get; }`
  - `float WalkCycleNormalized { get; }`
  - `bool HasFootGroundSupport { get; }`
  - `Vector3 LeftFootPosition { get; }`
  - `Vector3 RightFootPosition { get; }`
  - `bool TryGetAverageGroundNormal(out Vector2 normal)`
- **Semantik minimum yang harus dijaga:** event dipanggil saat footstep mendarat; `WalkCycleNormalized` tetap 0..1-ish untuk consumer animasi; foot positions tetap valid.

### 6.3 `PelvisController2DRebuild`
- Tidak ada public API eksternal yang ditemukan di dependency langsung, tapi field serialized existing harus tetap dipertahankan agar setup Inspector tidak hilang.
- Fitur existing yang wajib tetap berfungsi: walk bob, idle breathing, landing dip, inertia lean, forward walk lean, slope tilt.

### 6.4 Serialized fields (kompatibilitas Inspector)
- Jangan rename/remove serialized fields existing tanpa migrasi. Jika field diganti, pertahankan field lama sebagai fallback sementara (marked obsolete di komentar/tools internal saja bila perlu) sampai fase cleanup setelah tervalidasi.

---

## 7) Migration Plan Bertahap + Regression Test per Fase

### Fase A — Movement Foundation (Physics/Contact Stabilization)
**Tujuan:** stabilkan input + slope/stair contact tanpa mengubah feel leg/pelvis dulu.

**Perubahan target (terbatas):**
- Cache input jump di `Update()` (`jumpPressedConsumed`/`jumpHeld`), konsumsi di `FixedUpdate()`.
- Tambah ground normal probe + slope angle classification.
- Terapkan slope tangent projection saat walkable slope dan tidak climbing.
- Rapikan stair climb: prioritas eksplisit, hindari hard reset Y yang tidak perlu.
- Gunakan `ContactFilter2D` + buffer NonAlloc untuk ground/stair query.

**Jangan dihapus dulu:** logika climb existing, recoil, fall multiplier, serialized fields.

**Regression test Fase A:**
1. **Jump input consistency:** lompat berulang di FPS berbeda; tidak ada missed jump; low-jump tetap responsif.
2. **Flat ground:** jalan/berhenti/turn; tidak ada jitter Y/ground flicker berlebihan.
3. **Slope up/down:** karakter naik/turun slope walkable tanpa bounce/micro-jitter; kecepatan terasa konsisten.
4. **Stair step:** naik/turun tangga kecil; tidak nyangkut di riser; tidak terpental.
5. **Edge case:** lompat di tepi platform, landing di slope, bergerak sambil recoil.
6. **API check:** `Player_Animator` dan `CameraFollow2D` tetap compile dan berfungsi (`IsGrounded`, `Freeze`, velocity).

**Kriteria lolos:** tidak ada regresi kontrol, slope jitter turun jelas, jump tidak missed.

### Fase B — Leg Gait & Foot Placement (Anti-Slip, Snappier Step)
**Tujuan:** hilangkan foot sliding/floaty step dengan risiko minimal.

**Perubahan target (terbatas):**
- Tambah planted-foot sticking (lock X world + Y projection di X terkunci).
- Ganti swing arc ke quadratic Bézier + easing snappy (tetap support step-up tangga).
- Sederhanakan trigger step (intent direction + lag score), pertahankan guard minimal.
- Pastikan `OnFootstep` timing tetap saat landing.
- Kurangi sampling redundan, pakai NonAlloc buffer.

**Jangan dihapus dulu:** fitur stair-aware landing/slope clamp; fallback ke home saat ground invalid.

**Regression test Fase B:**
1. **Idle di slope:** kaki tidak slide/stick-slip saat diam.
2. **Walk stop:** berhenti dari jalan/lari -> kaki menempel, tidak dragging.
3. **Reverse direction:** balik arah cepat (kiri/kanan, termasuk mundur) tanpa deadlock langkah.
4. **Run/jump landing:** step timing natural, no moonwalk.
5. **Stairs:** step-up tidak over-kick; foot landing tidak melayang.
6. **Event/API:** `OnFootstep` masih terpanggil; `WalkCycleNormalized`, `Left/RightFootPosition`, `HasFootGroundSupport`, `TryGetAverageGroundNormal` tetap valid.

**Kriteria lolos:** slip berkurang drastis, langkah tidak deadlock, no regression di tangga.

### Fase C — Pelvis Bottom-Up (Grounded Weight)
**Tujuan:** pelvis mengikuti support kaki, bob jadi aditif.

**Perubahan target (terbatas):**
- Hitung support Y dari foot planted (berdasarkan swing/planted state).
- Target pelvis Y = base + support offset + additive bob/breath/landing dip.
- Gunakan effective grounded/support yang konsisten dengan leg untuk hindari flicker.
- Pertahankan lean/tilt/landing dip.

**Jangan dihapus dulu:** breathing, landing dip, inertia tilt, forward lean, slope tilt.

**Regression test Fase C:**
1. **Walk bob feel:** bob terasa “nempel ke tanah”, tidak membuat kaki mengejar.
2. **Idle breathing:** tetap halus saat diam.
3. **Landing:** landing dip terasa tapi stabil (tidak retrigger flicker).
4. **Slope walk:** pelvis tilt + support height tetap natural.
5. **Airborne:** pelvis tidak “jatuh” aneh mengikuti kaki; transisi mulus.
6. **Compatibility:** tidak ada null/ref error saat leg/movement belum siap.

**Kriteria lolos:** grounded feel meningkat, tidak ada jitter pelvis baru.

### Fase D — Polish, Tuning, Cleanup (Setelah A–C stabil)
**Tujuan:** rapikan parameter dan residu teknis tanpa mengubah kontrak.

**Perubahan target (terbatas):**
- Tuning parameter inspector (stride, step speed, overshoot, smoothing).
- Tambah debug gizmo opsional (normal, tangent, support foot, step target).
- Cleanup kode mati/flag yang benar-benar tidak terpakai **hanya setelah** tervalidasi.
- Dokumentasi singkat parameter recommended.

**Regression test Fase D:**
1. **Full movement matrix:** flat, slope up/down, stairs, jump, stop, reverse, recoil hit.
2. **Camera/anim integration:** camera look/grounded behavior dan animator grounded/moving tetap benar.
3. **Performance sanity:** profiler/console tidak ada error spam; raycast count masuk akal.
4. **Scene consistency:** cek `MainScene/TestScene/SampleScene` (nilai bounds/refs tidak rusak).

**Kriteria lolos:** feel konsisten antar scene, tidak ada regresi API/Inspector.

---

## 8) Detail Desain Pelengkap (Keputusan Final vs Tuning Play Mode)

> Bagian ini melengkapi desain utama. **Keputusan final** = aturan arsitektur yang harus dipatuhi saat implementasi. **Tuning Play Mode** = nilai/feel yang boleh disesuaikan tanpa mengubah kontrak/arsitektur.

### 8.1 Update Synchronization (Movement FixedUpdate -> Leg Update -> LateUpdate)

#### Keputusan final
- **Sumber snapshot fisika:** `PlatformerMovement` adalah satu-satunya penulis state fisika locomotion. Snapshot movement diselesaikan di akhir `FixedUpdate()` (setelah hitung input cache, ground contact/normal, stair/slope resolve, dan velocity final diterapkan). Snapshot yang dibaca consumer adalah state koheren dari tick fisika terakhir.
- **Isi snapshot minimum (existing/additive, read-only):** `IsGrounded`, `IsMoving`, `IsMovingOrSliding`, `MoveInputDirection`, `PlayerRigidbody.linearVelocity` (milik Rigidbody), `Speed`, `Freeze`; additive opsional: `GroundNormal`, `IsOnWalkableSlope`, `IsClimbingStep`.
- **Konsumsi oleh Leg:** `ProceduralBipedLeg2DRebuild` membaca snapshot movement **sekali di awal `Update()`** ke variabel lokal tick (`vel`, `isGrounded`, `moveDir`, dll.) lalu memakai salinan lokal itu sepanjang tick. Leg tidak boleh membaca movement berkali-kali di titik berbeda dalam tick yang sama untuk keputusan yang saling bergantung.
- **Larangan half-updated read:** Leg tidak memanggil query fisika movement dan tidak mengubah state movement. Movement tidak mengubah state leg/pelvis. Tidak ada komponen yang "menyelesaikan" state milik komponen lain. Komunikasi hanya lewat read-only snapshot/properti yang sudah final pada fase tick tersebut.
- **FixedUpdate bisa berjalan 0..N kali sebelum Update:** ini diterima. Leg memakai snapshot hasil tick fisika terakhir sebelum frame render saat ini (perilaku Unity yang diinginkan). Tidak ada interpolasi manual lintas snapshot.
- **Urutan apply pose (LateUpdate, wajib):**
  1. `ProceduralBipedLeg2DRebuild` (Execution Order `50`) menyelesaikan perhitungan gait/foot pose lalu **apply IK target transform** (`_leftTarget/_rightTarget` position+rotation) di `LateUpdate()`.
  2. `PelvisController2DRebuild` (Execution Order `100`) membaca foot pose/support hasil Leg yang sudah di-apply pada frame yang sama, lalu **apply pelvis transform** di `LateUpdate()`.
- **Kontrak urutan:** Pelvis tidak boleh berjalan sebelum Leg pada LateUpdate. Jika ada perubahan urutan script, order 50/100 tetap dipertahankan.

#### Tuning Play Mode
- Durasi grace ground/stable timer.
- Threshold speed untuk walking/idle/airborne.
- Apakah snapshot additive diekspos sebagai property publik tambahan (non-breaking) untuk debug.

### 8.2 Slope Projection (Tangent, Jump, Airborne, Landing, Stair Priority)

#### Keputusan final
- **Deteksi slope:** gunakan `groundNormal` dari probe kontak movement. Slope walkable hanya jika angle <= `maxSlopeAngle` dan normal valid. Tangent 2D dasar: `tangent = Vector2.Perpendicular(groundNormal)` / ekuivalen `(groundNormal.y, -groundNormal.x)`.
- **Arah tangent:** orientasikan tangent agar searah intent gerak horizontal tick ini. Acuan utama: tanda `targetSpeed` (dari input). Fallback: tanda `currentVelX` bila input nol tapi masih meluncur. Jika `dot(tangent, desiredDir) < 0`, balik tanda tangent. Ini mencegah tangent mendorong karakter ke arah berlawanan.
- **Kapan slope projection aktif:** hanya saat grounded pada walkable slope, **tidak** climbing stair, **tidak** pada tick jump, dan tidak dalam status airborne.
- **Prioritas stair climb:** evaluasi/resolve stair climb sebelum slope projection. Jika climb aktif atau climb valid dipicu, jalur climb yang dipakai dan slope projection di-skip. Slope projection baru boleh aktif setelah climb state selesai/clear.
- **Jump velocity (anti-override):** saat jump valid dipicu (input press yang dikonsumsi + syarat grounded terpenuhi), movement set `velocity.y = jumpForce` (mempertahankan X sesuai rules movement) dan menandai jump-airborne untuk tick itu. Slope projection **tidak boleh** menimpa velocity Y jump, tidak boleh memproyeksikan jump menjadi gerak menempel slope, dan tidak boleh me-reset Y. Low-jump/fall multiplier baru berlaku pada fase airborne sesuai kondisi tombol.
- **Airborne transition:** ketika kontak ground hilang melewati grace/fall-fast rule, state fisika menjadi airborne; movement berhenti memakai ground normal lama. Selama airborne, gunakan gravity/fall multiplier normal. Tidak ada tangent projection.
- **Landing:** saat landing terdeteksi, gunakan kontak/normal baru hanya jika valid. Pada tick landing, jangan paksa `velocity.y = 0` hanya karena slope; projection (jika dipakai) hanya untuk komponen sepanjang permukaan dan tidak boleh membatalkan landing/jump semantics yang sudah valid. Setelah landing stabil, slope projection boleh berjalan normal pada tick berikutnya.
- **Hasil akhir velocity:** Movement meng-apply velocity final sekali per FixedUpdate; tidak ada pass lain yang menimpa hasil climb/jump/slope secara diam-diam.

#### Tuning Play Mode
- `maxSlopeAngle`, threshold normal minimum.
- Apakah perlu small downhill stick force saat walkable slope (hanya jika perlu; default tidak wajib).
- Deadzone pemilihan arah tangent saat speed sangat kecil.
- Timing transisi climb->slope settle (1 tick atau smoothing kecil) berdasarkan feel.

### 8.3 Planted Foot Release (Invalid Ground / Edge / Over-constraint)

#### Keputusan final
- **Default planted foot:** posisi X world terkunci; Y/rotasi mengikuti proyeksi ground di X terkunci (stick). Ini mencegah foot sliding.
- **Kondisi wajib release planted foot:**
  1. **Ground invalid:** probe pada X terkunci (dengan tolerance kecil) tidak menemukan ground valid, atau hit tidak walkable (slope/normal tidak lolos filter).
  2. **Melewati edge / out of support:** jarak foot ke hip/body melebihi batas reach aman (`maxLegReach * releaseMargin`) atau foot tertinggal/terdepan melampaui batas drag yang diizinkan relatif arah support.
  3. **Diskontinuitas Y ekstrem:** selisih antara Y planted saat ini dan Y ground sample di X terkunci melebihi `maxPlantedSnapY` (indikasi step/ledge/wall), sehingga foot tidak boleh "teleport snap".
  4. **Transisi state gait:** saat masuk `Airborne`, kedua foot dilepas dari mode planted-contact dan masuk pose airborne blend (bukan tetap terkunci di world lama).
  5. **Dipilih untuk swing oleh gait solver:** release normal untuk memulai step.
- **Perilaku saat invalid/edge release (bukan swing normal):** foot ditandai `NeedsReplant` (internal). Kaki tidak mempertahankan X dunia lama tanpa batas. Solver mencoba replant ke posisi support valid terdekat (sekitar home/hip/proyeksi saat ini) pada evaluasi berikutnya.
- **Fallback bila replant gagal:** foot mengikuti target home/support lokal dengan smoothing terbatas dan **tidak** dihitung sebagai support planted yang valid sampai ground valid ditemukan. Ini mencegah lock di udara/edge.
- **Safety cap (final):** tidak ada planted lock tanpa batas; reach/drag cap selalu bisa memaksa release.

#### Tuning Play Mode
- `releaseMargin` terhadap `maxLegReach`.
- `maxFootBehindDistance`/drag threshold.
- `maxPlantedSnapY` untuk edge/step discontinuity.
- Kecepatan replant blend saat foot kembali ke ground valid.

### 8.4 Pelvis Support Smoothing (1 Foot / 2 Feet / Airborne Fallback)

#### Keputusan final
- **Sumber support height:** pelvis hanya memakai foot support yang valid dari Leg (world-space foot Y) sebagai basis bottom-up. Bob/breath/landing dip adalah offset aditif di atas basis support, bukan pengganti basis.
- **Mode support:**
  - **Dua foot planted valid:** `targetSupportY = average(leftFootY, rightFootY)`.
  - **Satu foot planted valid (kaki lain swing/invalid):** `targetSupportY = plantedFootY` (support foot tunggal).
  - **Tidak ada foot support valid / airborne:** `targetSupportY` fallback ke `lastValidSupportY` lalu blend halus menuju anchor body/hip-home (tanpa snap keras ke ground atau ke pose default).
- **Transisi mode (anti-snapping):** perubahan mode (2->1, 1->2, ground->airborne, airborne->ground) tidak langsung memindahkan pelvis Y. `currentSupportY` selalu di-smooth menuju `targetSupportY` (SmoothDamp/exp smoothing) dengan batas perubahan per frame/tick yang wajar.
- **Replant setelah invalid:** saat foot yang sempat invalid menjadi valid kembali, kontribusinya masuk lewat smoothing support yang sama (bukan loncatan langsung).
- **Landing:** landing dip diterapkan sebagai offset aditif turun sementara; pemulihan dip menggunakan rate terbatas. Landing tidak boleh menyebabkan support base melompat naik-turun mendadak.
- **Konsistensi data:** Pelvis mengevaluasi support dari pose Leg yang sudah di-apply (urutan LateUpdate 50 -> 100).

#### Tuning Play Mode
- Waktu smoothing `currentSupportY`.
- Max delta Y per detik (safety clamp).
- Bob amplitude/phase saat 1-foot vs 2-feet support.
- Kecepatan blend airborne fallback dan recovery landing dip.

## 9) Risiko & Mitigasi

- **Risiko:** perubahan slope/stair bentrok.  
  **Mitigasi:** prioritas state eksplisit (climb > slope projection > normal ground).
- **Risiko:** simplifikasi gait bikin deadlock.  
  **Mitigasi:** pertahankan guard minimal (single swing + cooldown + valid target check).
- **Risiko:** bottom-up pelvis bikin bob “hilang”.  
  **Mitigasi:** bob sebagai additive kecil di atas support, bukan pengganti support.
- **Risiko:** regresi script lain.  
  **Mitigasi:** kunci API publik/serialized fields; test dependency langsung (Animator/Camera).

---

## 9) Definisi Selesai (untuk implementasi nanti)
- Semua fase A–D punya kriteria lolos terpenuhi.
- Tidak ada breaking change pada public API/dependency langsung.
- Feel locomotion lebih grounded: no foot sliding jelas, no slope jitter, step lebih snappy, pelvis ikut support kaki.
- Fitur existing (stair assist, recoil, landing dip, inertia lean, slope tilt) tetap berfungsi.