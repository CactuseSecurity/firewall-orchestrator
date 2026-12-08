using System.Reflection;
using Bunit;
using FWO.Config.Api;
using FWO.Data.Modelling;
using FWO.Services.EventMediator;
using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;
using FWO.Ui.Data;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiOrderByDropdownCoverageTest
    {
        private sealed class SortItem
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
        }

        [Test]
        public async Task PropertyAndModeChangesReorderItemsAndNotifyTheParent()
        {
            await using BunitContext context = CreateContext(out EventMediator mediator);
            List<SortItem> items = [new() { Id = 2, Name = "Beta" }, new() { Id = 1, Name = "Alpha" }];
            List<SortItem>? latestOrder = null;
            int changeCount = 0;
            IRenderedComponent<OrderByDropdown<SortItem>> component = context.Render<OrderByDropdown<SortItem>>(parameters => parameters
                .Add(p => p.ElementProperties, ["Name", "Id"])
                .Add(p => p.Collection, items)
                .Add(p => p.CssClass, "custom-sort")
                .Add(p => p.CollectionReordered, EventCallback.Factory.Create<List<SortItem>>(this, sorted =>
                {
                    latestOrder = sorted;
                    changeCount++;
                })));

            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll(".custom-sort"), Has.Count.EqualTo(1));
                Assert.That(latestOrder!.Select(item => item.Name), Is.EqualTo((List<string>)["Alpha", "Beta"]));
            });
            component.Find("#toggle-order-mode-button").Click();
            Assert.Multiple(() =>
            {
                Assert.That(component.Instance.SelectedOrderMode, Is.EqualTo(OrderMode.Desc));
                Assert.That(latestOrder!.Select(item => item.Name), Is.EqualTo((List<string>)["Beta", "Alpha"]));
            });
            component.Find("#toggle-order-mode-button").Click();
            await component.InvokeAsync(() => component.Instance.SelectedProperty = "Id");
            Assert.That(latestOrder!.Select(item => item.Id), Is.EqualTo((List<int>)[1, 2]));

            int beforeSameSelection = changeCount;
            await component.InvokeAsync(() => component.Instance.SelectedProperty = "Id");
            await component.InvokeAsync(() => component.Instance.SelectedOrderMode = OrderMode.Asc);
            Assert.That(changeCount, Is.EqualTo(beforeSameSelection));

            mediator.Publish(nameof(FWO.Ui.Pages.NetworkModelling.EditAppRole), new CollectionChangedEvent());
            Assert.That(changeCount, Is.EqualTo(beforeSameSelection + 1));
            component.Instance.Dispose();
            mediator.Publish(nameof(FWO.Ui.Pages.NetworkModelling.EditAppRole), new CollectionChangedEvent());
            Assert.That(changeCount, Is.EqualTo(beforeSameSelection + 1));
        }

        [Test]
        public async Task CustomSortDelegatesToParentWithoutReordering()
        {
            await using BunitContext context = CreateContext(out _);
            List<SortItem> items = [new() { Id = 1 }, new() { Id = 2 }];
            int callbacks = 0;
            IRenderedComponent<OrderByDropdown<SortItem>> component = context.Render<OrderByDropdown<SortItem>>(parameters => parameters
                .Add(p => p.ElementProperties, ["Id"])
                .Add(p => p.Collection, items)
                .Add(p => p.CustomSort, true)
                .Add(p => p.CollectionReordered, EventCallback.Factory.Create<List<SortItem>>(this, _ => callbacks++)));

            await component.InvokeAsync(() => component.Instance.SelectedOrderMode = OrderMode.Desc);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(item => item.Id), Is.EqualTo((List<int>)[1, 2]));
                Assert.That(callbacks, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task MissingSelectionOrCollectionProducesClearErrors()
        {
            await using BunitContext context = CreateContext(out _);
            IRenderedComponent<OrderByDropdown<SortItem>> component = context.Render<OrderByDropdown<SortItem>>(parameters => parameters
                .Add(p => p.ElementProperties, [])
                .Add(p => p.CssClass, null));

            Assert.That(component.Instance.CssClass, Is.EqualTo(""));
            Assert.That(() => component.Instance.SelectedProperty = "Name",
                Throws.TypeOf<InvalidOperationException>());
            Assert.That(() => component.Instance.GetGenericOrderByExpression<SortItem>(" "),
                Throws.TypeOf<ArgumentException>());
            Assert.That(() => component.Instance.GetGenericOrderByExpression<SortItem>("Missing"),
                Throws.TypeOf<InvalidOperationException>());
            Func<SortItem, object> selector = component.Instance.GetGenericOrderByExpression<SortItem>("Name");
            Assert.That(selector(new SortItem { Name = "visible" }), Is.EqualTo("visible"));
        }

        [Test]
        public async Task IpPropertyUsesNumericAddressOrdering()
        {
            await using BunitContext context = CreateContext(out _);
            List<ModellingAppServer> servers =
            [
                new() { Ip = "10.0.0.10", IpEnd = "10.0.0.10" },
                new() { Ip = "10.0.0.2", IpEnd = "10.0.0.2" }
            ];
            List<ModellingAppServer>? sorted = null;
            IRenderedComponent<OrderByDropdown<ModellingAppServer>> component = context.Render<OrderByDropdown<ModellingAppServer>>(parameters => parameters
                .Add(p => p.ElementProperties, ["Ip"])
                .Add(p => p.Collection, servers)
                .Add(p => p.CollectionReordered, EventCallback.Factory.Create<List<ModellingAppServer>>(this, value => sorted = value)));

            Assert.That(sorted!.Select(server => server.Ip), Is.EqualTo((List<string>)["10.0.0.2", "10.0.0.10"]));
            Assert.That(OrderByDropdown<ModellingAppServer>.GetIPAddressRange(servers[0]), Is.Not.Null);
            Assert.That(() => OrderByDropdown<SortItem>.GetIPAddressRange(new SortItem()),
                Throws.TypeOf<NotImplementedException>());
        }

        [Test]
        public async Task UnsupportedOrderModeIsRejectedByDisplayAndToggle()
        {
            await using BunitContext context = CreateContext(out _);
            IRenderedComponent<OrderByDropdown<SortItem>> component = context.Render<OrderByDropdown<SortItem>>(parameters => parameters
                .Add(p => p.ElementProperties, ["Id"])
                .Add(p => p.Collection, [new SortItem { Id = 1 }])
                .Add(p => p.CustomSort, true));
            await component.InvokeAsync(() => component.Instance.SelectedOrderMode = (OrderMode)99);
            MethodInfo display = GetMethod<SortItem>("DisplayOrderModeButton");
            MethodInfo toggle = GetMethod<SortItem>("OnToggleOrderModeButtonClick");

            Assert.Multiple(() =>
            {
                Assert.That(() => display.Invoke(component.Instance, null), Throws.TypeOf<TargetInvocationException>()
                    .With.InnerException.TypeOf<NotImplementedException>());
                Assert.That(() => toggle.Invoke(component.Instance, null), Throws.TypeOf<TargetInvocationException>()
                    .With.InnerException.TypeOf<NotImplementedException>());
            });
        }

        private static MethodInfo GetMethod<T>(string name)
        {
            return typeof(OrderByDropdown<T>).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(OrderByDropdown<T>), name);
        }

        private static BunitContext CreateContext(out EventMediator mediator)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            mediator = new EventMediator();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton(new DomEventService());
            context.Services.AddSingleton<IEventMediator>(mediator);
            return context;
        }
    }
}
