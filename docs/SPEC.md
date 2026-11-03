# Specification
과목 프로젝트로 개발되는 기상 데이터 시각화 프로젝트의 요구사항 명세
타겟은 데스크탑 환경(Windows/macOS/Linux)만 지원, Godot Engine 4.7(.NET)으로 개발

## Data
### Supported Data Format
기본적으로 Equiangular Lat/Lon grid data를 지원한다.
기본적으로는 WeatherBench2의 형식(zarr)만을 지원한다.
### Data Load
#### Dataset Import
Import Dataset 버튼을 누르고, 로드할 경로(zarr)를 지정하면 

데이터셋의 모델은 기본적으로는 다음과 같다.
```
WeatherDataset
├── DatasetType
│   ├── Forecast
│   └── GroundTruth
│
├── Dimensions
│   ├── time                 [Required]
│   ├── latitude             [Required]
│   ├── longitude            [Required]
│   ├── prediction_timedelta [Forecast]
│   ├── level                [Optional]
│   └── ensemble             [Optional, Forecast]
│
└── Variables
    ├── 2m_temperature
    ├── temperature
    ├── geopotential
    ├── specific_humidity
    └── ...
```
차원에 prediction_timedelta가 있어야 Forecast로 취급하고, 아니면 GT로 취급한다.
(Init-time convention과 Valid-time convention을 모두 지원하며, 어떤 Convention으로 받을 지 선택)

데이터셋은 여러 개를 import할 수 있다. 다만 GT 데이터셋은 같은 Time 범위에 대해서는 오직 한 개만 Import할 수 있다. 만약 서로 다른 Time을 cover하는 데이터셋이라면 여러 개를 Import할 수 있으나, 어차피 시간대가 다르므로 Visualize할 때의 GT 값은 단 하나다.

데이터셋의 타입은 사실상 Forecast(Deterministic or Ensemble Mean), Forecast(Ensemble Member), GroundTruth로 3개에 해당하나, Forecast들은 둘 다 prediction_timedelta가 존재하고, 이에 따른 leadtime 제어 등이 중요한 기능이 되며, Ensemble member와 deterministic의 차이는 표출할 데이터를 정할 때 멤버 단위의 표출과 Ensemble mean, uncertainty, 그리고 GT와 비교하는 Metric 선택 등에서 달라질 뿐이다.

Ensemble 멤버는 보통 `number`(IFS ENS), `realization`(NeuralGCM), `member` 등으로 이름이 지어지나, 임의로 할 수 있다. 따라서, 차원에 time, lat, lon, prediction_timedelta, level 이외의 것이 존재하면 ensemble로 간주하며 ensemble 멤버의 차원명으로 무엇을 쓸 지를 물어보는 dialog를 띄운다.
Dialog에는 잠재적인 ensemble 멤버 차원 이름(time,lat,lon,prediction_timedelta,level에 해당 안하는 차원)들의 리스트를 띄워준다. 만약 잠재적인 ensemble 멤버 차원의 이름 중에 number나 realization, member가 있다면, 자동으로 그걸 입력값으로 넣어준다.

**Implementation Detail**
Godot + C# 조합에서 개발할 경우, 안정적인 Zarr 구현체가 없다.
따라서 C++을 이용해 GDExtension의 형태로 TensorStore 등의 라이브러리를 활용하여 Zarr를 읽는데 필요한 기능을 확장으로 사용할 수 있도록 해야 한다.

이 과정에서 메모리 복사를 최소화하기 위해 C# 측에서 메모리 공간을 제공하면 C++코드에서 바로 그 메모리 주소에 작성할 수 있는 형태로 만드는 것을 권장한다.
#### Dataset Load
Import된 데이터셋들에 대해 데이터를 로드할 범위와 방식을 정하고 실제 데이터를 메모리에 올린다.
최대 Leadtime 720시간으로 제한한다.

GT 데이터셋 하나만 존재하는 경우는 로드할 기준 시각과 로드하고 싶은 시간을 명시한다. 
시간은 슬라이더와 텍스트 입력 2가지 방법으로 모두 설정 가능해야 한다.

Pred 데이터셋이 존재하는 경우는, 해당 시간 범위에 더해서 Prediction LeadTime을 몇 시간까지 로드할 것인지도 정해줘야 한다. 이 역시 최대는 720시간으로 제한된다.

**Load는 각 데이터셋 중 한 데이터셋이라도 값이 존재하는 시간 범위라면 그 시간 범위에 대해서 Load할 수 있다. 다만, 그 시간 범위 내에 어떤 데이터셋도 데이터가 없다면 경고를 띄운다.** 그리고 이 Semantics에 의해 로드된 데이터 내에 결측치가 존재하도록 할 수 있는데, 그 경우 그냥 회색으로 띄워서 결측치임을 나타내준다.

## UI/UX Specification
UI는 기본적으로 크게 세 파트로 나눠서 기능을 분담한다.

- 상단 바: 데이터의 재생을 제어하며, Prediction 데이터를 표출하게 될 경우, 해당 시간을 Leadtime 얼마짜리 예측 데이터로 표출할 것인지도 설정한다.
- 왼쪽 패널: 데이터셋 Import 및 Load와 로드된 데이터 중 표출할 데이터 종류 등을 설정하도록 한다.
- 오른쪽 패널: 실제 Visualization을 제공하며, 왼쪽 패널에서의 설정에 따라 여러 개의 Visualization을 표출할 수도 있다.
### Screen layout
구체적인 레이아웃과 간단한 기능은 아래와 같이 정의된다.

- Screen(Vertical Layout)
	- TopBar(Vertical Layout)
		- MenuBar
			- Settings
			- Help
		- PlaybackController
			- ControlButtons (Horizontal Layout)
				- Initial Frame
				- Prev Frame
				- Play/Pause
				- Next Frame
				- End Frame
				- Repeat(Toggle)
				- Prediction Data Lead Time(If exists)
			- ControlInfo
				- Current Frame Index
				- Current Frame Datetime
			- TimeSlider
	- MainView(Horizontal Layout, Fills remaining window space)
		- LeftPanel
			- DatasetListPanel
				- DatasetImportPanel
				- DatasetLoadPanel: Import된 Dataset들에 대해서 어느 시간대를 import할 것인지 선택
			- VisualizationConfigurationPanel
				- ScreenSplitController: Visualization Panel을 얼마나, 어떻게 나눌 지 정의
				- **DataSelectorPanel**: ScreenSplitController에서 나눠놓은 VisualizationPanel에서 선택한 Visualization의 Data 선택을 제어하는 패널
		- RightPanel
			- VisualizationPanel: 여러 Visualization을 담는 Container
				- Visualization
					- Label(if set)
					- EarthModel(Sphere | EquiangularGrid | Mercator | Robinson | Mollweide)
					- Colorbar

### Widget Specifications
#### DataSelectorPanel

데이터 선택자는 Dataset Load 이후에 활성화된다.
화면 분할한 수만큼 선택을 할 수 있게 되며, DataSelectorPanel안에 여러 DataSelector들이 Row로서 들어가고, Panel은 그들을 리스트로 관리한다.

데이터 선택자는 데이터셋 선택, 레벨 선택, 변수 선택, 유도값 선택으로 표출할 데이터를 선택한다.
다만, 이 때 데이터셋 중 GT만큼은 데이터셋 각각 개별을 선택하는게 아니라 GT로 선택한다.
(Ex. 데이터셋1이 2015년 GT고 데이터셋2가 2016년 GT인 경우)

(데이터셋, 레벨, 변수, 유도값)의 예시:
(GT, 850, temperature, raw) -> GT의 T850 값을 표출
(DeterministicPred1, NoLevel, 2m_temperature, SquaredError) -> DeterministicPred1 데이터셋의 T2M의 GT에 대한 Squared Error 표출
(EnsemblePred1, 1000, specific_humidity, variance) -> EnsemblePred1 데이터셋의 1000hPa에 대한 Specific humidity의 variance 계산
(EnsemblePred1, 1000, specific_humidity, (raw, 0)) -> EnsemblePred1 데이터셋의 1000hPa에 대한 Specific humidity의 0번째 ensemble member raw 값 출력

예시에서 보면 알 수 있듯이, DeterministicePred와 EnsemblePred1의 경우 유도값 선택의 옵션이 다르다.
GT는 유도값이 raw만 존재하며,
DeterministicPred1의 경우 raw, Squared Error를 기본 제공한다.
EnsemblePred1의 경우 raw와 squared error의 경우 앙상블 멤버 번호를 함께 넣어 접근하며, variance, CRPS, mean 등은 앙상블 멤버 번호 없이(aggregate된 값이므로) 접근한다.

당연하지만 직접 유저가 텍스트로 입력해서 선택하는게 아니라, 각각의 선택을 드롭다운 등으로 구현해야 한다.
## Optimization Policy
### 1. Decoupling of grid data and mesh

이 프로그램의 최적화의 핵심은 그리드와 Mesh의 분리이다.
구면이던, 평면이던, **Fragment Shader를 이용해서 그 지점에서 표현해야 할 위경도를 구하고, 그것을 기반으로 텍스쳐 샘플링**을 한다. 텍스쳐 **샘플러는 기본적으로는 nearest**로 한다.

만약 Visualization에서 마우스를 호버링하면 해당 위치의 위경도 값과, 그 격자의 구체적인 값을 출력하는데, 그것 역시 Fragment shader에서 하는 것과 동일하게 값을 읽어온다.

#### Additional: Optimization of Sphere rendering
(선택사항, 생략해도 됨)
구면을 정이십면체 기반으로 분할해서 만들어낸다고 생각해보면, 한 면에 해당하는 Mesh를 20번 반복하면 구가 된다. -> InstanceRendering을 쓸 수 있으며, Frustum Culling을 적절히 할 수 있다.

그리고 이를 재귀적으로 생각하면, 정이십면체의 면을 나누어 만들어낸 각각의 삼각형 영역에 해당하는 mesh에 대해서도 정확히 통한다.

이를 이용하면 각 거리별로 구각에 대한 Mesh Template을 만들어놓고 Instance rendering을 하되, 가까이서 볼 수록 구각이 작은 만큼, 작은 구각에 대한 Instance rendering을 할 수 있다.

물론, 본 프로젝트는 그렇게 구면을 확대해 볼 일이 없을 테니 이 수준의 디테일한 행성 렌더링 수준의 최적화 구현을 무조건 해야 하는 것은 아니다.

### 2. Pre-computation or GPU-based fast operation

아래 값들은 유도되어 계산되는 값들이다.
- Ensemble Member가 제공되는 경우에는 Ensemble Mean 예보 자체를 유도해야 한다. 동시에 Uncertainty도 계산한다.
- Ensemble이 존재하고 GT가 존재할 경우 계산하게 될 격자별 CRPS, Ensemble Mean의 Squared Error
- Ensemble이 없고 GT가 존재할 경우 계산하게 될 격자별 Squared Error

Compute Shader를 통해 표출 선택 시 빠르게 계산하거나, 미리 계산값을 데이터셋 로드 확정 시점에 계산하여 캐싱해 둔다.(캐시 파일에 데이터 저장)
### 3. Data Loading
데이터 로딩은 크게 2가지로 볼 수 있다.
CPU 메모리에 데이터가 올라가는 것은 이 프로그램은 Dataset Load를 하게 되면 그 시점에 해당하는 시간 범위에 대해 모두 이루어진다. 시간 범위의 제한에 의해 모든 채널을 메모리에 올릴 수 있다.

GPU 메모리에 값을 텍스쳐의 형태로 올리는 것은 Data selector에서 실제로 특정 채널을 골라서 올리게 될 경우 올라가는데, 이 또한 해당 채널의 전체 Sequence를 Texture2DArray 형태로 올리게 되므로, 애니메이션 도중에 실시간으로 로딩을 할 필요가 없도록 한다.

이 프로그램 데이터 로딩의 핵심은 로딩할 데이터가 범위까지 결정되는 그 순간에 모든 데이터를 로딩함으로서 Interaction이 일어나는 동안에 로딩이 짧게 짧게 지속적으로 일어나는 상황을 최대한 방지하는 것이다.
## Constraints
- 최대한 코드로 UI를 정의하지 않는다. 동적으로 동작해야 해서 코드로 UI를 조작하는 부분이 존재할 수는 있으나, 기본적인 UI의 골격은 반드시 UI를 정의하는 언어(웹이면 HTML, 고도 엔진이면 Scene 자체)로 작성되어야 한다.
- 로직은 최대한 .NET 코드로 작성한다.(GDExtension 제외) 이는 GDScript의 낮은 성능 문제를 회피하기 위함이다.